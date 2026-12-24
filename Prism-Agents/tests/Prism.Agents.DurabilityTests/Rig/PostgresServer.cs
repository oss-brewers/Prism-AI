using Npgsql;
using Prism.Agents.Stores.PostgreSql;
using Prism.Workflows.Stores.PostgreSql;
using Testcontainers.PostgreSql;

namespace Prism.Agents.DurabilityTests.Rig;

/// <summary>The collection of the cases on PostgreSQL: they share one server, which starts only when one of them runs.</summary>
[CollectionDefinition(Name)]
public sealed class PostgresCollection : ICollectionFixture<PostgresServer>
{
    public const string Name = "PostgreSQL";
}

/// <summary>One PostgreSQL server in a container, removed at the end: its image is <c>PRISM_AGENTS_POSTGRES_IMAGE</c>, or
/// <c>postgres:17-alpine</c>. A template database is migrated once for Prism-Agents (by the owner, with a login of the runtime role) and for
/// Prism AI Workflow; each case gets a database of its own copied from it, so that the processes of one case claim no other case's runs.</summary>
public sealed class PostgresServer : IAsyncLifetime
{
    public const string AppLogin = "agents_app_login";
    public const string AppPassword = "app-password-for-tests";
    private const string Template = "durability_template";

    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Image).WithCommand("-c", "max_connections=800").Build();
    private string _owner = string.Empty;

    /// <summary>The server of the collection, once it has started: for a class fixture of a class of the collection.</summary>
    public static PostgresServer? Current { get; private set; }

    public static string Image { get; } = Environment.GetEnvironmentVariable("PRISM_AGENTS_POSTGRES_IMAGE") is { Length: > 0 } image ? image : "postgres:17-alpine";

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        _owner = new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { IncludeErrorDetail = true }.ConnectionString;
        await ExecuteAsync(_owner, $"CREATE DATABASE {Template}");
        var template = OwnerOf(Template);
        await MigrationRunner.MigrateAsync(template, DateTimeOffset.UtcNow, upTo: null, allowInsecureTransport: true, default);
        await ExecuteAsync(template, $"""
            DO $$ BEGIN IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = '{AppLogin}') THEN
                CREATE ROLE {AppLogin} LOGIN PASSWORD '{AppPassword}' NOBYPASSRLS; END IF; END $$;
            GRANT prism_agents_app TO {AppLogin};
            """);
        await new WorkflowMigrator(template).MigrateAsync();

        // A database is copied from the template only while nothing is connected to it.
        NpgsqlConnection.ClearAllPools();
        Current = this;
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await _container.DisposeAsync();
        }
        catch (Exception exception) when (exception is OperationCanceledException or HttpRequestException or TimeoutException)
        {
            await Console.Error.WriteLineAsync($"The PostgreSQL container could not be removed now; the reaper removes it: {exception.Message}");
        }
    }

    /// <summary>A database of its own for a case, copied from the migrated template.</summary>
    public async Task<DurableBackend> NewBackendAsync()
    {
        var name = "dur_" + Guid.NewGuid().ToString("N")[..16];
        await ExecuteAsync(_owner, $"CREATE DATABASE {name} TEMPLATE {Template}");
        var owner = OwnerOf(name);
        return new PostgreSqlBackend(owner, new NpgsqlConnectionStringBuilder(owner) { Username = AppLogin, Password = AppPassword }.ConnectionString);
    }

    /// <summary>Backs a database up with <c>pg_dump</c> in the server's container, in the custom format, as the backup procedure of
    /// <c>docs/operations/backup-and-restore.md</c> does (WP-9.3): one consistent snapshot of both schemas.</summary>
    /// <returns>The dump's path in the container.</returns>
    public async Task<string> BackupAsync(PostgreSqlBackend backend)
    {
        var database = new NpgsqlConnectionStringBuilder(backend.OwnerConnectionString).Database!;
        var file = $"/tmp/{database}-{Guid.NewGuid():N}.dump";
        await ExecInContainerAsync("pg_dump", "--username", SuperUser, "--format", "custom", "--file", file, database);
        return file;
    }

    /// <summary>Restores a dump of <see cref="BackupAsync"/> into a new database of the server with <c>pg_restore</c>, as the restore procedure does.</summary>
    public async Task<PostgreSqlBackend> RestoreAsync(string file)
    {
        var name = "restored_" + Guid.NewGuid().ToString("N")[..12];
        await ExecuteAsync(_owner, $"CREATE DATABASE {name}");
        await ExecInContainerAsync("pg_restore", "--username", SuperUser, "--dbname", name, "--exit-on-error", file);
        var owner = OwnerOf(name);
        return new PostgreSqlBackend(owner, new NpgsqlConnectionStringBuilder(owner) { Username = AppLogin, Password = AppPassword }.ConnectionString);
    }

    private string SuperUser => new NpgsqlConnectionStringBuilder(_owner).Username!;

    private async Task ExecInContainerAsync(params string[] command)
    {
        var result = await _container.ExecAsync(command);
        if (result.ExitCode != 0)
        {
            throw new InvalidOperationException($"{command[0]} exited with {result.ExitCode}: {result.Stderr}");
        }
    }

    private string OwnerOf(string database) => new NpgsqlConnectionStringBuilder(_owner) { Database = database }.ConnectionString;

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
