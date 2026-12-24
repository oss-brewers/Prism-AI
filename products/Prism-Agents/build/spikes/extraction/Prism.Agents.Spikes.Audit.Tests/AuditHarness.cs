using Microsoft.Extensions.Time.Testing;
using Npgsql;
using Prism.Agents.Spikes.Audit;
using Testcontainers.PostgreSql;

// Spike: replaces Prism-RAG's PostgresFixture (tests/PrismRag.Testing) and PlatformHarness (tests/PrismRag.Platform.Tests/PlatformTests.cs).
// Prism-RAG's harness migrates the Infrastructure and Platform modules with EF Core and builds the Platform module's services; this one
// makes a database, the role prismrag_app and Prism-RAG's audit schema (PrismRagAuditSchema.sql), and the writer and reader over it.
namespace Prism.Agents.Spikes.Audit.Tests;

/// <summary>One PostgreSQL server for the class, in a container that is removed at the end.</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private readonly PostgreSqlContainer _container = new PostgreSqlBuilder(Image).Build();

    public static string Image { get; } = Environment.GetEnvironmentVariable("PRISM_AGENTS_POSTGRES_IMAGE") is { Length: > 0 } image ? image : "postgres:17-alpine";

    public string ServerConnectionString { get; private set; } = string.Empty;

    public async ValueTask InitializeAsync()
    {
        await _container.StartAsync();
        ServerConnectionString = new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { IncludeErrorDetail = true }.ConnectionString;
        await PlatformHarness.ExecuteAsync(ServerConnectionString, "CREATE ROLE prismrag_app NOLOGIN");
    }

    public async ValueTask DisposeAsync() => await _container.DisposeAsync();

    /// <summary>A new, empty database on the server; its connection string, as the server's superuser.</summary>
    public async Task<string> CreateDatabaseAsync()
    {
        var name = $"audit_{Guid.NewGuid():N}";
        await PlatformHarness.ExecuteAsync(ServerConnectionString, $"CREATE DATABASE {name}");
        return new NpgsqlConnectionStringBuilder(ServerConnectionString) { Database = name }.ConnectionString;
    }
}

[CollectionDefinition(Name)]
public sealed class PlatformDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Platform database";
}

/// <summary>Prism-RAG's audit schema on a database of its own, with a fake clock, the writer and the reader.</summary>
internal sealed class PlatformHarness : IAsyncDisposable
{
    private PlatformHarness(string database, FakeTimeProvider time)
    {
        Database = database;
        Time = time;
        Log = new AuditLogWriter(database, time);
        Reader = new AuditLogReader(database);
    }

    public string Database { get; }

    public FakeTimeProvider Time { get; }

    public IAuditLog Log { get; }

    public AuditLogReader Reader { get; }

    public static async Task<PlatformHarness> CreateAsync(PostgresFixture server)
    {
        var database = await server.CreateDatabaseAsync();
        // As Prism-RAG's migrator leaves the application role: every right on the tables and sequences, before the audit migration revokes.
        await ExecuteAsync(database, "GRANT USAGE ON SCHEMA public TO prismrag_app; ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT ALL ON TABLES TO prismrag_app; ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT ALL ON SEQUENCES TO prismrag_app;");
        await ExecuteAsync(database, AuditTables.Schema);
        return new PlatformHarness(database, new FakeTimeProvider(new DateTimeOffset(2026, 11, 26, 9, 0, 0, TimeSpan.Zero)));
    }

    public async Task<long> CountAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Runs a statement as the database's owner, who is not the application role.</summary>
    public async Task<string?> OwnerExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        try
        {
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            return null;
        }
        catch (PostgresException exception)
        {
            return exception.SqlState;
        }
    }

    /// <summary>The actions of the log, newest first.</summary>
    // Spike: in place of AuditLogReader.ListAsync (an EF Core query, left behind), which the first case reads its actions through.
    public async Task<IReadOnlyList<string>> ActionsAsync()
    {
        await using var connection = new NpgsqlConnection(Database);
        await connection.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand("SELECT action FROM audit_events ORDER BY sequence DESC LIMIT 10", connection);
        await using var reader = await command.ExecuteReaderAsync(TestContext.Current.CancellationToken);
        var actions = new List<string>();
        while (await reader.ReadAsync(TestContext.Current.CancellationToken))
        {
            actions.Add(reader.GetString(0));
        }

        return actions;
    }

    public static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    public ValueTask DisposeAsync()
    {
        using var connection = new NpgsqlConnection(Database);
        NpgsqlConnection.ClearPool(connection);
        return ValueTask.CompletedTask;
    }
}
