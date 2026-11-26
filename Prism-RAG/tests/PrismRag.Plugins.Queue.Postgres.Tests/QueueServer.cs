using Npgsql;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Plugins.Queue.Postgres.Tests;

/// <summary>
/// One PostgreSQL container for every test of this assembly, and a fresh database with the plugin's tables for each
/// fixture or test that asks for one. The container is removed when the test process ends.
/// </summary>
internal static class QueueServer
{
    private static readonly Lazy<Task<PostgresFixture>> _server = new(StartAsync);

    /// <summary>A new database with the plugin's schema applied.</summary>
    public static async Task<string> CreateDatabaseAsync(CancellationToken cancellationToken)
    {
        var server = await _server.Value.ConfigureAwait(false);
        var database = await server.CreateDatabaseAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        foreach (var script in QueuePostgresSchema.Schema.Scripts)
        {
            await using var command = new NpgsqlCommand(script.Sql, connection);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return database;
    }

    /// <summary>The plugin's database access on a new database, with settings a test may change.</summary>
    public static async Task<QueueDatabase> CreateAsync(CancellationToken cancellationToken, Action<QueuePostgresOptions>? configure = null)
    {
        var options = new QueuePostgresOptions { ConnectionString = await CreateDatabaseAsync(cancellationToken).ConfigureAwait(false) };
        configure?.Invoke(options);
        return new QueueDatabase(options);
    }

    public static async Task<long> CountAsync(QueueDatabase database, string sql)
    {
        await using var connection = await database.OpenAsync(TestContext.Current.CancellationToken);
        await using var command = new NpgsqlCommand(sql, connection);
        return Convert.ToInt64(await command.ExecuteScalarAsync(TestContext.Current.CancellationToken), System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task<PostgresFixture> StartAsync()
    {
        var server = new PostgresFixture();
        await server.InitializeAsync().ConfigureAwait(false);
        return server;
    }
}
