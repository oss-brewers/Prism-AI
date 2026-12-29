using Npgsql;
using PrismRag.Abstractions.Search;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Plugins.Search.Postgres.Tests;

/// <summary>
/// One PostgreSQL container for every test of this assembly, and a fresh database for each fixture or test that asks
/// for one, prepared as the migrator prepares the platform's: the application role, then the plugin's scripts, run
/// by the owner. The store then works as the application role, under row-level security.
/// </summary>
internal static class SearchServer
{
    private static readonly Lazy<Task<PostgresFixture>> _server = new(StartAsync);

    /// <summary>A new database with the plugin's schema applied, as the owning login sees it.</summary>
    public static async Task<string> CreateDatabaseAsync(CancellationToken cancellationToken, int? scripts = null)
    {
        var server = await _server.Value.ConfigureAwait(false);
        var database = await server.CreateDatabaseAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await ExecuteAsync(connection, """
            DO $role$
            BEGIN
                IF NOT EXISTS (SELECT FROM pg_roles WHERE rolname = 'prism_rag_app') THEN
                    CREATE ROLE prism_rag_app NOLOGIN;
                END IF;
            EXCEPTION WHEN duplicate_object OR unique_violation THEN NULL;
            END
            $role$;
            GRANT USAGE ON SCHEMA public TO prism_rag_app;
            ALTER DEFAULT PRIVILEGES IN SCHEMA public GRANT SELECT, INSERT, UPDATE, DELETE ON TABLES TO prism_rag_app;
            """, cancellationToken).ConfigureAwait(false);
        foreach (var script in SearchPostgresSchema.Schema.Scripts.Take(scripts ?? int.MaxValue))
        {
            await ExecuteAsync(connection, script.Sql, cancellationToken).ConfigureAwait(false);
        }

        return database;
    }

    /// <summary>The store on a new database.</summary>
    public static async Task<PostgresSearchIndexProvider> CreateAsync(CancellationToken cancellationToken, SearchCapabilities masked = SearchCapabilities.None, Action<PostgresSearchOptions>? configure = null)
    {
        var options = new PostgresSearchOptions { ConnectionString = await CreateDatabaseAsync(cancellationToken).ConfigureAwait(false), Partitions = 4 };
        configure?.Invoke(options);
        return new PostgresSearchIndexProvider(new SearchDatabase(options), TimeProvider.System, masked);
    }

    /// <summary>Runs SQL as the owning login.</summary>
    public static async Task ExecuteAsync(NpgsqlConnection connection, string sql, CancellationToken cancellationToken)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task<PostgresFixture> StartAsync()
    {
        var server = new PostgresFixture();
        await server.InitializeAsync().ConfigureAwait(false);
        return server;
    }
}
