using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Security;
using Prism.Agents.Storage;

namespace Prism.Agents.Stores.PostgreSql.Tests;

/// <summary>WP-9.4, R-25: the management role's connection (<c>ManagementConnectionString</c>, <c>TenantManagementConnectionStrings</c>) is read,
/// validated and resolved for every database; without it a read across tenants is refused. R-15: <see cref="PostgreSqlStores.Create"/> and the
/// owner's entry points hold a connection to the TLS rule before they connect. R-16: each connection allowed without TLS is named for the start-up
/// log.</summary>
[Trait("Category", "Unit")]
public sealed class TransportAndManagementTests
{
    private const string Secure = "Host=db;Database=agents;Username=app;Password=p;SSL Mode=VerifyFull";
    private const string Management = "Host=db;Database=agents;Username=mgmt;Password=m;SSL Mode=VerifyFull";

    [Fact]
    public void The_management_connections_are_read_from_configuration_and_validated_with_their_fixes()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Agents:Stores:PostgreSql:ConnectionString"] = Secure,
            ["Prism:Agents:Stores:PostgreSql:ManagementConnectionString"] = Management,
            ["Prism:Agents:Stores:PostgreSql:TenantConnectionStrings:acme"] = Secure + ";Database=acme",
            ["Prism:Agents:Stores:PostgreSql:TenantManagementConnectionStrings:acme"] = Management + ";Database=acme",
        }).Build();
        var options = new PostgreSqlStoreOptions();
        options.Bind(configuration);

        (options.ManagementConnectionString, options.TenantManagementConnectionStrings["acme"]).Should().Be((Management, Management + ";Database=acme"));
        Validate(options).Should().BeEmpty();
        Validate(new PostgreSqlStoreOptions { ConnectionString = Secure, ManagementConnectionString = Secure }).Should().ContainSingle()
            .Which.Should().Contain("ManagementConnectionString").And.Contain("same login");
        Validate(new PostgreSqlStoreOptions { ConnectionString = Secure, ManagementConnectionString = "Host=db;Username=mgmt" }).Should().ContainSingle()
            .Which.Should().Contain("ManagementConnectionString: It does not ask for TLS");
        Validate(new PostgreSqlStoreOptions { ConnectionString = Secure, ManagementConnectionString = " " }).Should().ContainSingle().Which.Should().Contain("It is empty");
        Validate(new PostgreSqlStoreOptions { ConnectionString = Secure, ManagementConnectionString = Management, TenantManagementConnectionStrings = { ["ghost"] = Management } })
            .Should().ContainSingle().Which.Should().Contain("TenantManagementConnectionStrings:ghost").And.Contain("no entry in TenantConnectionStrings");
        Validate(new PostgreSqlStoreOptions { ConnectionString = Secure, TenantConnectionStrings = { ["acme"] = Secure }, TenantManagementConnectionStrings = { ["acme"] = Management } })
            .Should().ContainSingle().Which.Should().Contain("ManagementConnectionString is not set");
    }

    [Fact]
    public async Task Every_database_is_reached_as_the_management_login_and_none_without_one()
    {
        await using var resolver = new DefaultTenantConnectionResolver(new PostgreSqlStoreOptions
        {
            ConnectionString = "Host=shared;Database=agents;Username=app;Password=a",
            ManagementConnectionString = "Host=shared;Database=agents;Username=mgmt;Password=m",
            TenantConnectionStrings = { ["acme"] = "Host=own;Database=acme;Username=app;Password=a", ["globex"] = "Host=far;Database=globex;Username=app;Password=a" },
            TenantManagementConnectionStrings = { ["globex"] = "Host=far;Database=globex;Username=globex_mgmt;Password=g" },
        });
        await using var none = new DefaultTenantConnectionResolver(new PostgreSqlStoreOptions { ConnectionString = "Host=shared;Database=agents" });

        var databases = (await resolver.ListManagementDatabasesAsync(default)).Select(d => new Npgsql.NpgsqlConnectionStringBuilder(d.ConnectionString)).ToList();

        databases.Select(d => (d.Host, d.Database, d.Username)).Should().Equal(("shared", "agents", "mgmt"), ("own", "acme", "mgmt"), ("far", "globex", "globex_mgmt"));
        (await none.ListManagementDatabasesAsync(default)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_read_across_tenants_without_a_management_connection_is_refused_before_any_connection()
    {
        await using var stores = PostgreSqlStores.Create("Host=db;Database=agents", configure: o => o.AllowInsecureTransport = true);

        var runs = () => stores.Management.ListRunsAsync(Scopes.Any(), new ManagementRunQuery { Limit = 10 }, default).AsTask();
        var reconcile = () => stores.Quotas.ReconcileAllAsync(default).AsTask();

        var error = (await runs.Should().ThrowAsync<AgentException>()).Which.Error;
        error.Code.Should().Be(AgentErrorCodes.ConfigurationInvalid);
        error.Message.Should().Contain("ManagementConnectionString").And.Contain("prism_agents_management");
        (await reconcile.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ConfigurationInvalid);
    }

    [Fact]
    public async Task Stores_and_the_owners_entry_points_refuse_a_plain_text_connection_unless_it_is_allowed()
    {
        const string plain = "Host=127.0.0.1;Port=1;Database=agents;Username=owner;Password=o;Timeout=1";

        var create = () => PostgreSqlStores.Create(plain);
        Func<Task> migrate = () => MigrationRunner.MigrateAsync(plain, DateTimeOffset.UnixEpoch, default);
        Func<Task> pending = () => MigrationRunner.PendingAsync(plain, default);
        Func<Task> purge = () => PostgreSqlAuditMaintenance.PurgeAsync(plain, DateTimeOffset.UnixEpoch, null, default);
        Func<Task> report = () => PostgreSqlAgentVersionReport.ListAsync(plain, default);

        create.Should().Throw<AgentConfigurationException>().Which.Errors.Single().Setting.Should().Be("Prism:Agents:Stores:PostgreSql:ConnectionString");
        foreach (var call in new[] { migrate, pending, purge, report })
        {
            var refusal = (await call.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Single();
            (refusal.Message + refusal.Fix).Should().Contain("TLS").And.Contain("--allow-insecure-transport");
        }

        // Allowed, the same calls go on to connect, and fail as a database that cannot be reached does, not as a refusal of the transport.
        (await Record.ExceptionAsync(() => MigrationRunner.MigrateAsync(plain, DateTimeOffset.UnixEpoch, upTo: null, allowInsecureTransport: true, default)))
            .Should().NotBeOfType<AgentConfigurationException>().And.NotBeNull();
        await using var allowed = PostgreSqlStores.Create(plain, configure: o => o.AllowInsecureTransport = true);
        allowed.Connections.Should().BeOfType<DefaultTenantConnectionResolver>();
    }

    [Fact]
    public void Each_connection_allowed_without_tls_is_named_without_its_credentials_and_none_when_tls_is_required()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents().AddPostgreSqlStores(new ConfigurationBuilder().Build(), o =>
        {
            o.ConnectionString = "Host=db;Database=agents;Username=app;Password=app-secret;SSL Mode=Disable";
            o.TenantConnectionStrings["acme"] = "Host=own;Database=acme;Username=app;Password=app-secret;SSL Mode=VerifyFull";
            o.ManagementConnectionString = "Host=db;Database=agents;Username=mgmt;Password=mgmt-secret";
            o.AllowInsecureTransport = true;
        });
        using var provider = services.BuildServiceProvider();

        var named = provider.GetServices<IPlainTextConnectionSource>().SelectMany(s => s.PlainTextConnections()).ToList();

        named.Select(c => (c.Connection, c.Address, c.Setting)).Should().Equal(
            ("The PostgreSQL stores' connection (ConnectionString)", "postgresql://db:5432/agents (SSL Mode=Disable)", "Prism:Agents:Stores:PostgreSql:AllowInsecureTransport"),
            ("The PostgreSQL stores' management connection (ManagementConnectionString)", "postgresql://db:5432/agents (SSL Mode=Prefer)", "Prism:Agents:Stores:PostgreSql:AllowInsecureTransport"));
        string.Join(' ', named).Should().NotContain("secret");
        new PostgreSqlPlainText(Options.Create(new PostgreSqlStoreOptions { ConnectionString = "Host=db" })).PlainTextConnections().Should().BeEmpty("plain text is not allowed");
    }

    private static List<string> Validate(PostgreSqlStoreOptions options) => [.. new PostgreSqlStoreOptionsValidator().Collect(options).Select(e => e.ToString())];

    // A scope for the reader, as the core's authorisation service issues one.
    private sealed class Scopes : ManagementScopeIssuer
    {
        public static ManagementScope Any() => Issue("ops", "runs.read_all_tenants", "audit-1");
    }
}
