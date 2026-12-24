using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Prism.Agents.Conformance.Stores;
using Prism.Agents.Stores.PostgreSql;
using Testcontainers.PostgreSql;

[assembly: AssemblyFixture(typeof(Prism.Agents.IntegrationTests.PostgresFixture))]

namespace Prism.Agents.IntegrationTests;

/// <summary>One PostgreSQL server for the run, in a container that is removed at the end: its image is <c>PRISM_AGENTS_POSTGRES_IMAGE</c>, or
/// <c>postgres:17-alpine</c>. The shared database is migrated by the owner, and a login of the runtime role connects to it; a test that needs a
/// database of its own asks for a new one.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    public const string AppLogin = "agents_app_login";
    public const string AppPassword = "app-password-for-tests";
    public const string ManagementLogin = "agents_management_login";
    public const string ManagementPassword = "management-password-for-tests";

    // The project's classes run in parallel, and each database a test makes has pools of its own (the owner's, the runtime role's, the management
    // role's and Prism AI Workflow's): 400 slots were used up under load (the integration pass of 2026-12-24, third). The server takes 1,000, an
    // idle pooled connection is closed after 10 seconds (Npgsql keeps one 5 minutes), and the fixture's own statements use no pool.
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Image)
        .WithCommand("-c", "max_connections=1000")
        .Build();

    public static string Image { get; } = Environment.GetEnvironmentVariable("PRISM_AGENTS_POSTGRES_IMAGE") is { Length: > 0 } image ? image : "postgres:17-alpine";

    /// <summary>The superuser's connection to the shared database, which the migration runner uses as the owner.</summary>
    public string OwnerConnectionString { get; private set; } = string.Empty;

    /// <summary>The runtime role's connection to the shared database.</summary>
    public string AppConnectionString { get; private set; } = string.Empty;

    public MigrationResult FirstMigration { get; private set; } = null!;

    /// <summary>The fixture of <c>TCK-STORE</c> and the store half of <c>TCK-TENANCY</c>, over the shared database.</summary>
    public PostgreSqlStoreFixture Stores { get; private set; } = null!;

    public int ServerVersion { get; private set; }

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        OwnerConnectionString = new NpgsqlConnectionStringBuilder(_container.GetConnectionString())
        {
            IncludeErrorDetail = true,
            ConnectionIdleLifetime = 10,
            ConnectionPruningInterval = 5,
        }.ConnectionString;
        FirstMigration = await MigrationRunner.MigrateAsync(OwnerConnectionString, DateTimeOffset.UtcNow, upTo: null, allowInsecureTransport: true, default);
        await ExecuteAsync(OwnerConnectionString, $"""
            DO $$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{AppLogin}') THEN
                CREATE ROLE {AppLogin} LOGIN PASSWORD '{AppPassword}' NOBYPASSRLS; END IF; END $$;
            GRANT prism_agents_app TO {AppLogin};
            DO $$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{ManagementLogin}') THEN
                CREATE ROLE {ManagementLogin} LOGIN PASSWORD '{ManagementPassword}' NOBYPASSRLS; END IF; END $$;
            GRANT prism_agents_management TO {ManagementLogin};
            """);
        AppConnectionString = AppOf(OwnerConnectionString);
        ServerVersion = Convert.ToInt32(await ScalarAsync(OwnerConnectionString, "SELECT current_setting('server_version_num')::integer / 10000"));
        Stores = new PostgreSqlStoreFixture(AppConnectionString);
    }

    // The container's removal can outlast the engine client's time limit on a busy engine; it is not a test's outcome, and Testcontainers' reaper
    // removes the container when the run ends, so a failure to remove it is reported and does not fail every test of the assembly.
    public async ValueTask DisposeAsync()
    {
        if (Stores is not null)
        {
            await Stores.DisposeAsync();
        }

        try
        {
            await _container.DisposeAsync();
        }
        catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException or TimeoutException)
        {
            await Console.Error.WriteLineAsync($"The PostgreSQL container could not be removed now; the reaper removes it: {exception.Message}");
        }
    }

    /// <summary>The runtime role's connection to a database of the server.</summary>
    public static string AppOf(string ownerConnectionString) =>
        new NpgsqlConnectionStringBuilder(ownerConnectionString) { Username = AppLogin, Password = AppPassword }.ConnectionString;

    /// <summary>The management role's connection to a database of the server (WP-9.4, R-25): a login of <c>prism_agents_management</c> alone.</summary>
    public static string ManagementOf(string connectionString) =>
        new NpgsqlConnectionStringBuilder(connectionString) { Username = ManagementLogin, Password = ManagementPassword }.ConnectionString;

    /// <summary>A fresh, empty database on the server; the owner's connection to it.</summary>
    public async Task<string> NewDatabaseAsync()
    {
        var name = "db_" + Guid.NewGuid().ToString("N")[..12];
        await ExecuteAsync(OwnerConnectionString, $"CREATE DATABASE {name}");
        return new NpgsqlConnectionStringBuilder(OwnerConnectionString) { Database = name }.ConnectionString;
    }

    /// <summary>A fresh database, migrated; the owner's and the runtime role's connections to it.</summary>
    public async Task<(string Owner, string App)> NewMigratedDatabaseAsync()
    {
        var owner = await NewDatabaseAsync();
        await MigrationRunner.MigrateAsync(owner, DateTimeOffset.UtcNow, upTo: null, allowInsecureTransport: true, default);
        return (owner, AppOf(owner));
    }

    public static async Task ExecuteAsync(string connectionString, string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(Unpooled(connectionString));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var value in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        await command.ExecuteNonQueryAsync();
    }

    public static async Task<object?> ScalarAsync(string connectionString, string sql, params object[] parameters)
    {
        await using var connection = new NpgsqlConnection(Unpooled(connectionString));
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var value in parameters)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = value });
        }

        return await command.ExecuteScalarAsync();
    }

    // A statement of the fixture or a test's check opens a connection of its own and closes it: no idle connection of it stays in a pool.
    private static string Unpooled(string connectionString) => new NpgsqlConnectionStringBuilder(connectionString) { Pooling = false }.ConnectionString;

    /// <summary>The PostgreSQL stores over a database, as the runtime role reaches it, with TLS not required (the container has none), and reads
    /// across tenants through the management role's login (WP-9.4, R-25).</summary>
    public static PostgreSqlStores StoresOver(string appConnectionString, TimeProvider? time = null, Action<PostgreSqlStoreOptions>? configure = null) =>
        PostgreSqlStores.Create(appConnectionString, time ?? new FakeTimeProvider(new DateTimeOffset(2026, 12, 23, 9, 0, 0, TimeSpan.Zero)), o =>
        {
            o.AllowInsecureTransport = true;
            o.ManagementConnectionString = ManagementOf(appConnectionString);
            configure?.Invoke(o);
        });
}

/// <summary>The one factory method an adapter writes to run <c>TCK-STORE</c> (design 03, section 8): one set of PostgreSQL stores over the shared
/// database. Each case uses tenants of its own, so the cases share it.</summary>
public sealed class PostgreSqlStoreFixture(string appConnectionString) : IStoreFixture, IAsyncDisposable
{
    public PostgreSqlStores PostgreSql { get; } = PostgresFixture.StoresOver(appConnectionString);

    public ValueTask<StoreSet> CreateStoresAsync(CancellationToken ct) =>
        ValueTask.FromResult(new StoreSet(PostgreSql.Runs, PostgreSql.Journal, PostgreSql.Sessions, PostgreSql.Tenants, PostgreSql.Audit, PostgreSql.Files) { ContextItems = PostgreSql.ContextItems, Data = PostgreSql.Data });

    public ValueTask DisposeAsync() => PostgreSql.DisposeAsync();
}
