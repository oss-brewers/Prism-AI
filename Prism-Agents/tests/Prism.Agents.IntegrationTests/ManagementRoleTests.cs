using System.Security.Claims;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Prism.Agents.Cli;
using Prism.Agents.Conformance.Isolation;
using Prism.Agents.Conformance.Stores;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;

namespace Prism.Agents.IntegrationTests;

/// <summary>WP-9.4, R-25 (the owner's decision of 2026-12-24): reads across tenants use a PostgreSQL role of their own,
/// <c>prism_agents_management</c> (migration <c>V0012__management_role.sql</c>). The runtime role, even when it sets <c>prism.scope</c> itself,
/// reads no other tenant's rows; the management role reads every tenant's and writes nothing; the management reader and the quota reconciler
/// connect through <c>ManagementConnectionString</c> and refuse without it; and the start-up check refuses a runtime login that holds the
/// management role and a management login that does not, or that also holds the application role.</summary>
[Trait("Category", "Integration")]
[Trait("Category", "Security")]
public sealed class ManagementRoleTests(PostgresFixture db)
{
    private const string InsufficientPrivilege = "42501";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_runtime_role_that_sets_the_scope_itself_reads_only_its_own_tenant_and_the_management_role_reads_both()
    {
        var (app, seed) = await SeedAsync();
        var (a, b) = (seed.First.Tenant.Value, seed.Second.Tenant.Value);

        // The runtime role sets the scope through the procedure every store calls, and directly, with and without a tenant.
        (await CountAsync(app, "CALL prism_agents.enter_session('', 'management')")).Should().Be(0, "the scope alone shows the runtime role nothing");
        (await CountAsync(app, "SELECT set_config('prism.scope', 'system', true)")).Should().Be(0);
        (await TenantsAsync(app, $"CALL prism_agents.enter_session('{a}', 'management')")).Should().Equal([a], "with its tenant's setting it reads that tenant alone");
        (await TenantsAsync(PostgresFixture.ManagementOf(app), "CALL prism_agents.enter_session('', 'management')")).Should().BeEquivalentTo([a, b], "the management role reads both");
        (await CountAsync(PostgresFixture.ManagementOf(app), "SELECT 1")).Should().Be(0, "and without the scope nothing");
    }

    [Fact]
    public async Task The_management_role_writes_nothing_and_reads_only_what_management_reads_need()
    {
        var (app, seed) = await SeedAsync();
        var management = PostgresFixture.ManagementOf(app);
        var tenant = seed.First.Tenant.Value;

        (await RefusalAsync(management, $"CALL prism_agents.enter_session('{tenant}', 'management'); UPDATE prism_agents.runs SET agent_name = agent_name")).Should().Be(InsufficientPrivilege);
        (await RefusalAsync(management, $"CALL prism_agents.enter_session('{tenant}', 'management'); DELETE FROM prism_agents.runs")).Should().Be(InsufficientPrivilege);
        (await RefusalAsync(management, $"CALL prism_agents.enter_session('{tenant}', 'management'); INSERT INTO prism_agents.tenant_quotas (tenant_id, kind, limit_value, updated_at) VALUES ('{tenant}', 'concurrent_runs', 1, now())"))
            .Should().Be(InsufficientPrivilege);
        (await RefusalAsync(management, "CALL prism_agents.enter_session('', 'management'); SELECT count(*) FROM prism_agents.session_messages"))
            .Should().Be(InsufficientPrivilege, "the role reads the runs, the tenants and the quota counters, not content");
        (await RefusalAsync(management, "CALL prism_agents.enter_session('', 'management'); SELECT count(*) FROM prism_agents.audit_records")).Should().Be(InsufficientPrivilege);
        (await RefusalAsync(app, "SET ROLE prism_agents_management")).Should().NotBeNull("the runtime role cannot take the management role");
    }

    [Fact]
    public async Task The_management_reader_reads_every_tenant_through_the_management_connection_and_refuses_without_one()
    {
        var (app, seed) = await SeedAsync();
        await using var stores = PostgresFixture.StoresOver(app);
        await using var runtimeOnly = PostgresFixture.StoresOver(app, configure: o => o.ManagementConnectionString = null);
        var scope = TestIssuer.Scope();

        var runs = await stores.Management.ListRunsAsync(scope, new ManagementRunQuery { Limit = 50 }, Ct);
        var tenants = await stores.Management.ListTenantsAsync(scope, new TenantQuery { Limit = 50 }, Ct);
        var refused = async () => await runtimeOnly.Management.ListRunsAsync(scope, new ManagementRunQuery { Limit = 50 }, Ct);
        var reconcile = async () => await runtimeOnly.Quotas.ReconcileAllAsync(Ct);

        runs.Items.Select(r => r.Tenant).Should().Contain([seed.First.Tenant, seed.Second.Tenant]);
        tenants.Items.Select(t => t.Id).Should().Contain([seed.First.Tenant, seed.Second.Tenant]);
        var error = (await refused.Should().ThrowAsync<AgentException>()).Which.Error;
        error.Code.Should().Be(AgentErrorCodes.ConfigurationInvalid);
        error.Message.Should().Contain("ManagementConnectionString");
        (await reconcile.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ConfigurationInvalid);
    }

    [Fact]
    public async Task The_start_up_check_refuses_a_runtime_login_that_holds_the_management_role_and_a_management_login_that_does_not_or_also_writes()
    {
        var (owner, app) = await db.NewMigratedDatabaseAsync();
        var options = new PostgreSqlStoreOptions { AllowInsecureTransport = true };
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var (both, runtimeWithManagement) = ($"r25_both_{suffix}", $"r25_runtime_{suffix}");
        await PostgresFixture.ExecuteAsync(owner, $"""
            CREATE ROLE {both} LOGIN PASSWORD 'both-password' NOBYPASSRLS; GRANT prism_agents_app, prism_agents_management TO {both};
            CREATE ROLE {runtimeWithManagement} LOGIN PASSWORD 'runtime-password' NOBYPASSRLS; GRANT prism_agents_app, prism_agents_management TO {runtimeWithManagement};
            """);

        await using var runtime = NpgsqlDataSource.Create(app);
        await using var management = NpgsqlDataSource.Create(PostgresFixture.ManagementOf(app));
        await using var widened = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(app) { Username = runtimeWithManagement, Password = "runtime-password" }.ConnectionString);
        await using var writer = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(app) { Username = both, Password = "both-password" }.ConnectionString);

        await SchemaGuard.CheckAsync(runtime, options, Ct);
        await SchemaGuard.CheckManagementAsync(management, options, Ct);
        (await Refused(() => SchemaGuard.CheckAsync(widened, options, Ct))).Should().Contain("prism_agents_management").And.Contain("ConnectionString");
        (await Refused(() => SchemaGuard.CheckManagementAsync(runtime, options, Ct))).Should().Contain("not a member of prism_agents_management").And.Contain("ManagementConnectionString");
        (await Refused(() => SchemaGuard.CheckManagementAsync(writer, options, Ct))).Should().Contain("prism_agents_app as well");
    }

    [Fact]
    public async Task A_host_checks_the_management_databases_at_start_and_its_reads_across_tenants_use_them()
    {
        var (_, app) = await db.NewMigratedDatabaseAsync();
        var options = new PostgreSqlStoreOptions { ConnectionString = app, ManagementConnectionString = app + ";Application Name=same-login", AllowInsecureTransport = true };
        await using var resolver = new DefaultTenantConnectionResolver(options);
        var guard = new SchemaGuard(resolver, Microsoft.Extensions.Options.Options.Create(options));

        var start = async () => await guard.StartingAsync(Ct);

        // The runtime login named as the management login: refused, since the database would ignore its scope.
        (await start.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().Contain(e => e.Setting.EndsWith("ManagementConnectionString", StringComparison.Ordinal));
        (await resolver.ListManagementDatabasesAsync(Ct)).Should().ContainSingle();
    }

    // The integration pass of 2026-12-24 (third): every reader across tenants of a composed host, against R-25. The operator's routes
    // (/admin/tenants, /admin/runs) call ITenantAdministration.ListTenantsAsync and IRunReader.ListAcrossTenantsAsync; retention finds its tenants
    // the same way. Through the management login they read both tenants; without one they refuse with configuration.invalid, and the tool's
    // retention pass over every tenant says which option is missing. (The health check reads schema_info alone, and `agents list` reads under
    // the owner's connection: neither reads across tenants as the runtime.)
    [Fact]
    public async Task Every_read_across_tenants_of_a_host_goes_through_the_management_login_and_refuses_without_one()
    {
        var (app, seed) = await SeedAsync();
        var operatorCaller = new ClaimsPrincipal(new ClaimsIdentity([new Claim("sub", "operator"), new Claim(ClaimTypes.Name, "operator")], "test"));
        TenantId[] both = [seed.First.Tenant, seed.Second.Tenant];

        await using (var host = Compose(app, PostgresFixture.ManagementOf(app)))
        {
            var tenants = await host.GetRequiredService<ITenantAdministration>().ListTenantsAsync(operatorCaller, new TenantQuery(), Ct);
            var runs = await host.GetRequiredService<IRunReader>().ListAcrossTenantsAsync(operatorCaller, new ManagementRunQuery(), Ct);
            var retention = await Prism.Agents.Lifecycle.RetentionService.Create(host).RunOnceAsync(Ct);

            tenants.Items.Select(t => t.Id).Should().Contain(both);
            runs.Items.Select(r => r.Tenant).Distinct().Should().Contain(both);
            retention.Should().NotBeNull();
        }

        await using (var host = Compose(app, management: null))
        {
            var tenants = async () => await host.GetRequiredService<ITenantAdministration>().ListTenantsAsync(operatorCaller, new TenantQuery(), Ct);
            var runs = async () => await host.GetRequiredService<IRunReader>().ListAcrossTenantsAsync(operatorCaller, new ManagementRunQuery(), Ct);

            (await tenants.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ConfigurationInvalid);
            (await runs.Should().ThrowAsync<AgentException>()).Which.Error.Message.Should().Contain("ManagementConnectionString");
        }

        using var output = new StringWriter();
        using var error = new StringWriter();
        var code = await PrismAgentsCli.RunAsync(["retention", "purge", "--connection", app, "--allow-insecure-transport", "--runs-days", "5"], output, error,
            new Dictionary<string, string?>(), Ct);
        code.Should().NotBe(0, "a pass over every tenant needs the management login");
        (output.ToString() + error.ToString()).Should().Contain("management");
    }

    private static ServiceProvider Compose(string app, string? management)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IPermissionAuthorizer>(new GrantAll());
        services.AddPrismAgents().AddPostgreSqlStores(configure: o =>
        {
            o.ConnectionString = app;
            o.ManagementConnectionString = management;
            o.AllowInsecureTransport = true;
        });
        return services.BuildServiceProvider();
    }

    private sealed class GrantAll : IPermissionAuthorizer
    {
        public ValueTask<bool> IsGrantedAsync(ClaimsPrincipal caller, TenantId tenant, string permission, ResourceRef? resource, CancellationToken ct) => ValueTask.FromResult(true);
    }

    private async Task<(string App, TwoTenantSeed Seed)> SeedAsync()
    {
        var (_, app) = await db.NewMigratedDatabaseAsync();
        await using var stores = PostgresFixture.StoresOver(app);
        var ticks = new DateTimeOffset(2026, 12, 24, 9, 0, 0, TimeSpan.Zero).UtcTicks;
        var seed = await TwoTenantSeed.SeedAsync(new StoreSet(stores.Runs, stores.Journal, stores.Sessions, stores.Tenants, stores.Audit, stores.Files), new TwoTenantFixture("r25"),
            () => new DateTimeOffset(Interlocked.Add(ref ticks, TimeSpan.TicksPerSecond), TimeSpan.Zero), Ct);
        return (app, seed);
    }

    // The rows of runs one session sees after its setting, in one transaction.
    private static async Task<long> CountAsync(string connectionString, string setting) => (await TenantsAsync(connectionString, setting)).Count;

    private static async Task<List<string>> TenantsAsync(string connectionString, string setting)
    {
        await using var connection = new NpgsqlConnection(Unpooled(connectionString));
        await connection.OpenAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using (var set = new NpgsqlCommand(setting, connection, transaction))
        {
            await set.ExecuteNonQueryAsync(Ct);
        }

        await using var read = new NpgsqlCommand("SELECT DISTINCT tenant_id FROM prism_agents.runs ORDER BY tenant_id", connection, transaction);
        var tenants = new List<string>();
        await using var reader = await read.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            tenants.Add(reader.GetString(0));
        }

        return tenants;
    }

    private static async Task<string?> RefusalAsync(string connectionString, string sql)
    {
        try
        {
            await using var connection = new NpgsqlConnection(Unpooled(connectionString));
            await connection.OpenAsync(Ct);
            await using var transaction = await connection.BeginTransactionAsync(Ct);
            await using var command = new NpgsqlCommand(sql, connection, transaction);
            await command.ExecuteNonQueryAsync(Ct);
            await transaction.RollbackAsync(Ct);
            return null;
        }
        catch (PostgresException refused)
        {
            return refused.SqlState;
        }
    }

    // The class's own connections hold no idle connection in a pool, so that the server's slots stay free for the other classes.
    private static string Unpooled(string connectionString) => new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString;

    private static async Task<string> Refused(Func<Task> check)
    {
        var failure = await Record.ExceptionAsync(check);
        return failure.Should().BeOfType<AgentConfigurationException>().Which.Message + string.Join(' ', ((AgentConfigurationException)failure!).Errors.Select(e => $"{e.Setting} {e.Message}"));
    }

    // A scope for the reader, as the core's authorisation service issues one after its check and audit record; the database, not the scope, decides
    // what a login reads.
    private sealed class TestIssuer : ManagementScopeIssuer
    {
        public static ManagementScope Scope() => Issue("ops-test", "runs.read_all_tenants", "audit-r25");
    }
}
