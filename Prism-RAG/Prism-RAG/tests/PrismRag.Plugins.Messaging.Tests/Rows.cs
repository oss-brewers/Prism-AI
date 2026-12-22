using Microsoft.Extensions.Time.Testing;
using Npgsql;
using PrismRag.Abstractions.Messaging;
using PrismRag.Plugins.Queue.Postgres;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Plugins.Messaging.Tests;

/// <summary>
/// The PostgreSQL rows a broker's jobs are kept in: one container for the assembly and a database with the queue
/// plugin's tables for each fixture, with a fake clock the kit moves.
/// </summary>
internal static class Rows
{
    private static readonly Lazy<Task<PostgresFixture>> _server = new(StartAsync);

    /// <summary>The queue on the rows of a new database, and the clock it reads.</summary>
    public static async Task<(IJobQueue Queue, QueueDatabase Database, FakeTimeProvider Clock)> CreateAsync()
    {
        var server = await _server.Value.ConfigureAwait(false);
        var connectionString = await server.CreateDatabaseAsync().ConfigureAwait(false);
        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync().ConfigureAwait(false);
            foreach (var script in QueuePostgresSchema.Schema.Scripts)
            {
                await using var command = new NpgsqlCommand(script.Sql, connection);
                await command.ExecuteNonQueryAsync().ConfigureAwait(false);
            }
        }

        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 5, 9, 0, 0, TimeSpan.Zero));
        var database = new QueueDatabase(new QueuePostgresOptions { ConnectionString = connectionString, PollInterval = TimeSpan.FromMilliseconds(500) });
        return (new PostgresJobQueue(database, clock), database, clock);
    }

    private static async Task<PostgresFixture> StartAsync()
    {
        var server = new PostgresFixture();
        await server.InitializeAsync().ConfigureAwait(false);
        return server;
    }
}
