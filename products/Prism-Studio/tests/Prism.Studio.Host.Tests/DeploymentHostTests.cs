using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Npgsql;
using Prism.Agents;
using Prism.Studio.Migrator;
using Prism.Studio.TestSupport;
using AgentsRunId = Prism.Agents.RunId;

namespace Prism.Studio.Host.Tests;

/// <summary>T12.4, L11, section 6: a host reads <c>schema_info</c> before its work starts; an older schema is refused with the command to run, one
/// at the version or newer is accepted, and a database that does not answer is left to readiness.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class SchemaGateTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static WebApplication Runtime(string connection)
    {
        var builder = HostCompositionTests.Builder(
            ("Prism:Studio:Host:Roles", "runtime"),
            ("Prism:Studio:Stores:PostgreSql:ConnectionString", connection),
            ("Prism:Gateway:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Agents:Stores:PostgreSql:AllowInsecureTransport", "true"),
            ("Prism:Studio:Runtime:ContentKey", Convert.ToBase64String(new byte[32])));
        builder.AddPrismStudioHost();
        var app = builder.Build();
        app.MapPrismStudioHost();
        return app;
    }

    private static async Task ExecuteAsync(string owner, string sql)
    {
        await using var connection = new NpgsqlConnection(owner);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    [Fact]
    public async Task A_host_on_an_older_schema_refuses_to_start_and_names_the_command()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await ExecuteAsync(owner, $"DELETE FROM prism_studio.schema_info WHERE version = {StudioSchemaGate.Needed}");
        await using var host = Runtime(app);
        var start = () => host.StartAsync(Ct);
        (await start.Should().ThrowAsync<StudioConfigurationException>())
            .Which.Problems.Should().ContainSingle().Which.Should().Contain($"version {StudioSchemaGate.Needed - 1}").And.Contain("prism-studio migrate --all");
    }

    [Fact]
    public async Task A_host_on_a_newer_schema_starts_as_an_upgrade_in_progress()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await ExecuteAsync(owner, "INSERT INTO prism_studio.schema_info (version, name, checksum, applied_at) VALUES (9999, 'from_a_newer_build', 'x', now())");
        await using var host = Runtime(app);
        await host.StartAsync(Ct);
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task The_version_reads_none_on_an_empty_database_and_nothing_where_the_database_does_not_answer()
    {
        var empty = await postgres.CreateDatabaseAsync();
        (await StudioSchemaGate.ReadVersionAsync(empty, Ct)).Should().Be(0);
        (await StudioSchemaGate.ReadVersionAsync("Host=127.0.0.1;Port=1;Database=none;Username=u;Password=p", Ct)).Should().BeNull();

        // Unreachable: the gate lets the host start, and readiness says the rest.
        var settings = StudioHostSettings.Read(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Studio:Host:Roles"] = "runtime",
            ["Prism:Studio:Stores:PostgreSql:ConnectionString"] = "Host=127.0.0.1;Port=1;Database=none;Username=u;Password=p",
        }).Build());
        await new StudioSchemaGate(settings, NullLogger<StudioSchemaGate>.Instance).StartingAsync(Ct);
    }

    [Fact]
    public void The_refusal_names_the_versions_and_the_command()
    {
        StudioSchemaGate.Refusal(32, 32).Should().BeNull();
        StudioSchemaGate.Refusal(40, 32).Should().BeNull();
        StudioSchemaGate.Refusal(0, 32).Should().Contain("no schema prism_studio").And.Contain("prism-studio migrate --all");
        StudioSchemaGate.Refusal(31, 32).Should().Contain("version 31").And.Contain("version 32").And.Contain("prism-studio-migrator");
    }
}

/// <summary>T12.4, L11, section 6: the hosts' login has data rights only, with row-level security forced: it cannot alter a table, and reads no row
/// of a workspace without that workspace's scope. The migrator's management login reads Prism-Agents' runs across tenants and writes nothing.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class DatabaseRoleTests(PostgreSqlFixture postgres)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(Ct);
    }

    private static async Task<long> CountInAsync(string connectionString, string workspace)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using (var scope = new NpgsqlCommand("SELECT set_config('prism.tenant_id', @w, false)", connection))
        {
            scope.Parameters.AddWithValue("w", workspace);
            await scope.ExecuteNonQueryAsync(Ct);
        }

        await using var count = new NpgsqlCommand("SELECT count(*) FROM prism_studio.outbox_messages", connection);
        return (long)(await count.ExecuteScalarAsync(Ct))!;
    }

    [Fact]
    public async Task The_hosts_login_cannot_alter_a_table_and_reads_no_row_without_a_workspace_scope()
    {
        var (owner, app) = await postgres.CreateMigratedDatabaseAsync();
        await ScalarAsync(owner, """
            INSERT INTO prism_studio.outbox_messages (id, workspace_id, type, payload, occurred_at, available_at)
            VALUES (gen_random_uuid(), 'acme', 'test.event', '{}', now(), now())
            """);

        var alter = () => ScalarAsync(app, "ALTER TABLE prism_studio.outbox_messages ADD COLUMN extra integer");
        (await alter.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        var create = () => ScalarAsync(app, "CREATE TABLE prism_studio.intruder (id integer)");
        (await create.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
        var drop = () => ScalarAsync(app, "DROP TABLE prism_studio.outbox_messages");
        (await drop.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);

        (await ScalarAsync(app, "SELECT count(*) FROM prism_studio.outbox_messages")).Should().Be(0L, "no workspace's scope is set");
        (await CountInAsync(app, "globex")).Should().Be(0L);
        (await CountInAsync(app, "acme")).Should().Be(1L);
        (await ScalarAsync(app, "SELECT rolbypassrls OR rolsuper FROM pg_roles WHERE rolname = current_user")).Should().Be(false);

        // Every workspace-owned table of the schema forces its row-level security, so that not even its owner's role reads around it.
        (await ScalarAsync(owner, """
            SELECT count(*) FROM pg_class c JOIN pg_namespace n ON n.oid = c.relnamespace
             WHERE n.nspname = 'prism_studio' AND c.relkind IN ('r', 'p') AND c.relrowsecurity AND NOT c.relforcerowsecurity
            """)).Should().Be(0L);
    }

    [Fact]
    public async Task The_management_login_reads_across_prism_agents_tenants_and_writes_nothing()
    {
        var (owner, _) = await postgres.CreateMigratedDatabaseAsync();
        var file = Path.Combine(Path.GetTempPath(), $"management-{Guid.NewGuid():N}");
        await File.WriteAllTextAsync(file, "  management-test-password\n", Ct);
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Prism:Studio:Stores:PostgreSql:ManagementPasswordFile"] = file,
                ["Prism:Studio:Stores:PostgreSql:AppPassword"] = "from-the-setting",
            }).Build();
            SuiteMigrator.Password(configuration, "AppPassword").Should().Be("from-the-setting");
            SuiteMigrator.Password(configuration, "Missing").Should().BeNull();
            var password = SuiteMigrator.Password(configuration, "ManagementPassword");
            password.Should().Be("management-test-password");

            var login = "mgmt_" + Guid.NewGuid().ToString("N")[..8];
            await SuiteMigrator.GrantRolesAsync(owner, login, password, SuiteMigrator.ManagementRoles, Ct);
            await SuiteMigrator.GrantRolesAsync(owner, login, password, SuiteMigrator.ManagementRoles, Ct);
            var management = new NpgsqlConnectionStringBuilder(owner) { Username = login, Password = password }.ConnectionString;
            (await ScalarAsync(management, "SELECT pg_has_role(current_user, 'prism_agents_management', 'MEMBER')")).Should().Be(true);
            (await ScalarAsync(management, "SELECT count(*) FROM prism_agents.runs")).Should().Be(0L);
            var write = () => ScalarAsync(management, "DELETE FROM prism_agents.runs");
            (await write.Should().ThrowAsync<PostgresException>()).Which.SqlState.Should().Be(PostgresErrorCodes.InsufficientPrivilege);
            var bad = () => SuiteMigrator.GrantRolesAsync(owner, "Not-A-Login", null, SuiteMigrator.ManagementRoles, Ct);
            await bad.Should().ThrowAsync<ArgumentException>();
        }
        finally
        {
            File.Delete(file);
        }
    }
}

/// <summary>T12.4, the item of T4.7: the host's key ring is encrypted at rest with the deployment's key file or certificate, and the environment
/// Production refuses a host without either.</summary>
public sealed class KeyRingProtectionTests
{
    private static IConfiguration Settings(params (string Key, string? Value)[] values) =>
        new ConfigurationBuilder().AddInMemoryCollection(values.Select(v => KeyValuePair.Create(v.Key, v.Value))).Build();

    private static string TempFile(string content)
    {
        var file = Path.Combine(Path.GetTempPath(), $"keyring-{Guid.NewGuid():N}");
        File.WriteAllText(file, content);
        return file;
    }

    [Fact]
    public void A_key_file_encrypts_each_key_and_only_the_same_key_decrypts_it()
    {
        var key = RandomNumberGenerator.GetBytes(32);
        var file = TempFile(Convert.ToBase64String(key) + "\n");
        try
        {
            var services = new ServiceCollection();
            KeyRingProtection.Add(services, Settings((KeyRingProtection.KeyFileKey, file)), production: true).Should().BeEmpty();
            using var provider = services.BuildServiceProvider();
            provider.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlEncryptor.Should().BeOfType<KeyFileXmlEncryptor>();

            var plain = new XElement("key", new XAttribute("id", "1"), new XElement("secret", "the master key"));
            var encrypted = provider.GetRequiredService<KeyFileXmlEncryptor>().Encrypt(plain);
            encrypted.DecryptorType.Should().Be<KeyFileXmlDecryptor>();
            encrypted.EncryptedElement.ToString().Should().NotContain("the master key");
            new KeyFileXmlDecryptor(provider).Decrypt(encrypted.EncryptedElement).ToString().Should().Be(plain.ToString());

            var other = new KeyFileXmlEncryptor(RandomNumberGenerator.GetBytes(32));
            FluentActions.Invoking(() => other.Decrypt(encrypted.EncryptedElement)).Should().Throw<CryptographicException>().WithMessage("*same*KeyFile*");
            FluentActions.Invoking(() => new KeyFileXmlDecryptor(new ServiceCollection().BuildServiceProvider()).Decrypt(encrypted.EncryptedElement))
                .Should().Throw<CryptographicException>().WithMessage("*has none*");
            FluentActions.Invoking(() => new KeyFileXmlEncryptor(new byte[16])).Should().Throw<ArgumentException>();
        }
        finally
        {
            File.Delete(file);
        }
    }

    [Fact]
    public void A_certificate_protects_the_ring()
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=prism-studio-key-ring", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));
        var pfx = Path.Combine(Path.GetTempPath(), $"keyring-{Guid.NewGuid():N}.pfx");
        File.WriteAllBytes(pfx, certificate.Export(X509ContentType.Pkcs12, "pfx-test"));
        var password = TempFile("pfx-test");
        var publicOnly = Path.Combine(Path.GetTempPath(), $"keyring-{Guid.NewGuid():N}.pfx");
        File.WriteAllBytes(publicOnly, X509CertificateLoader.LoadCertificate(certificate.Export(X509ContentType.Cert)).Export(X509ContentType.Pkcs12));
        try
        {
            var services = new ServiceCollection();
            KeyRingProtection.Add(services, Settings((KeyRingProtection.CertificateFileKey, pfx), (KeyRingProtection.CertificatePasswordFileKey, password)), production: true)
                .Should().BeEmpty();
            using var provider = services.BuildServiceProvider();
            provider.GetRequiredService<IOptions<KeyManagementOptions>>().Value.XmlEncryptor.Should().NotBeNull();

            KeyRingProtection.Add(new ServiceCollection(), Settings((KeyRingProtection.CertificateFileKey, pfx)), production: true)
                .Should().ContainSingle().Which.Should().Contain(KeyRingProtection.CertificatePasswordFileKey);
            KeyRingProtection.Add(new ServiceCollection(), Settings((KeyRingProtection.CertificateFileKey, publicOnly)), production: true)
                .Should().ContainSingle().Which.Should().Contain("without its private key");
        }
        finally
        {
            File.Delete(pfx);
            File.Delete(password);
            File.Delete(publicOnly);
        }
    }

    [Fact]
    public void Wrong_settings_are_named_and_production_requires_a_protection()
    {
        var shortKey = TempFile(Convert.ToBase64String(new byte[16]));
        try
        {
            KeyRingProtection.Add(new ServiceCollection(), Settings(), production: false).Should().BeEmpty();
            KeyRingProtection.Add(new ServiceCollection(), Settings(), production: true).Should().ContainSingle().Which.Should().Contain(KeyRingProtection.KeyFileKey);
            KeyRingProtection.Add(new ServiceCollection(), Settings((KeyRingProtection.KeyFileKey, shortKey), (KeyRingProtection.CertificateFileKey, "x.pfx")), production: true)
                .Should().ContainSingle().Which.Should().Contain("both set");
            KeyRingProtection.Add(new ServiceCollection(), Settings((KeyRingProtection.KeyFileKey, shortKey)), production: true)
                .Should().ContainSingle().Which.Should().Contain("32 bytes");
            KeyRingProtection.Add(new ServiceCollection(), Settings((KeyRingProtection.KeyFileKey, shortKey + ".missing")), production: true)
                .Should().ContainSingle().Which.Should().Contain("could not be read");
            KeyRingProtection.Add(new ServiceCollection(), Settings((KeyRingProtection.CertificateFileKey, shortKey + ".missing")), production: true)
                .Should().ContainSingle().Which.Should().Contain("PKCS #12");
        }
        finally
        {
            File.Delete(shortKey);
        }
    }

    [Fact]
    public void A_production_host_without_a_protection_does_not_start()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { EnvironmentName = "Production" });
        builder.Configuration["Prism:Studio:Host:Roles"] = "runtime";
        builder.Configuration["Prism:Studio:Stores:PostgreSql:ConnectionString"] = "Host=db.invalid;Database=prism;Username=u;Password=p";
        FluentActions.Invoking(() => builder.AddPrismStudioHost()).Should().Throw<StudioConfigurationException>().WithMessage("*KeyRing:KeyFile*");
    }
}

/// <summary>T12.4, the decision on the item of T12.3: a run started over Prism-Agents' API on a runtime host takes Studio's run identifier from the
/// metadata, so that Studio's run links are keyed alike on either binding.</summary>
public sealed class StudioRunIdRunnerTests
{
    private static RunRequest Request(IReadOnlyDictionary<string, string> metadata, AgentsRunId? run = null) =>
        new() { Agent = "support", Input = [], Metadata = metadata, Run = run };

    [Fact]
    public async Task A_start_takes_studios_run_identifier_where_it_names_none()
    {
        var studio = "run_0195f0a0000070008000000000000001";
        StudioRunIdRunner.WithStudioRun(Request(new Dictionary<string, string> { [StudioRunIdRunner.RunMetadata] = studio })).Run!.Value.Value.Should().Be(studio);
        StudioRunIdRunner.WithStudioRun(Request(new Dictionary<string, string>())).Run.Should().BeNull();
        StudioRunIdRunner.WithStudioRun(Request(new Dictionary<string, string> { [StudioRunIdRunner.RunMetadata] = "not a run id!" })).Run.Should().BeNull();
        var named = new AgentsRunId("run_0195f0a0000070008000000000000002");
        StudioRunIdRunner.WithStudioRun(Request(new Dictionary<string, string> { [StudioRunIdRunner.RunMetadata] = studio }, named)).Run.Should().Be(named);

        var inner = Substitute.For<IAgentRunner>();
        var runner = new StudioRunIdRunner(inner);
        var request = Request(new Dictionary<string, string> { [StudioRunIdRunner.RunMetadata] = studio });
        await runner.StartAsync(request, CancellationToken.None);
        await inner.Received().StartAsync(Arg.Is<RunRequest>(r => r.Run!.Value.Value == studio), Arg.Any<CancellationToken>());
        await runner.RunAsync(request, CancellationToken.None);
        await inner.Received().RunAsync(Arg.Is<RunRequest>(r => r.Run!.Value.Value == studio), Arg.Any<CancellationToken>());
        _ = runner.RunStreamingAsync(request, CancellationToken.None);
        inner.Received().RunStreamingAsync(Arg.Is<RunRequest>(r => r.Run!.Value.Value == studio), Arg.Any<CancellationToken>());
        var tenant = new Prism.Agents.Tenancy.TenantId("acme");
        await runner.AttachAsync(tenant, named, CancellationToken.None);
        await inner.Received().AttachAsync(tenant, named, Arg.Any<CancellationToken>());
    }

    [Fact]
    public void The_registered_runner_is_wrapped_in_whichever_form_it_was_registered()
    {
        var instance = Substitute.For<IAgentRunner>();
        foreach (var registration in new[]
                 {
                     ServiceDescriptor.Singleton(instance),
                     ServiceDescriptor.Singleton<IAgentRunner>(_ => instance),
                 })
        {
            IServiceCollection services = new ServiceCollection();
            services.Add(registration);
            StudioRunIdRunner.Decorate(services);
            using var provider = services.BuildServiceProvider();
            provider.GetRequiredService<IAgentRunner>().Should().BeOfType<StudioRunIdRunner>();
        }

        IServiceCollection typed = new ServiceCollection();
        typed.Add(ServiceDescriptor.Singleton<IAgentRunner, StubRunner>());
        StudioRunIdRunner.Decorate(typed);
        using (var provider = typed.BuildServiceProvider())
        {
            provider.GetRequiredService<IAgentRunner>().Should().BeOfType<StudioRunIdRunner>();
        }

        FluentActions.Invoking(() => StudioRunIdRunner.Decorate(new ServiceCollection())).Should().Throw<InvalidOperationException>();
    }

    private sealed class StubRunner : IAgentRunner
    {
        public ValueTask<RunHandle> StartAsync(RunRequest request, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<Prism.Agents.Runs.RunResult> RunAsync(RunRequest request, CancellationToken ct) => throw new NotSupportedException();

        public IAsyncEnumerable<Prism.Agents.Events.RunEvent> RunStreamingAsync(RunRequest request, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<RunHandle> AttachAsync(Prism.Agents.Tenancy.TenantId tenant, AgentsRunId run, CancellationToken ct) => throw new NotSupportedException();
    }
}
