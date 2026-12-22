using Npgsql;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Tests;

/// <summary>
/// One PostgreSQL container for every test of this assembly, and a fresh database with Prism Workflow's schema for each
/// fixture or test that asks for one. The container is removed when the test process ends.
/// </summary>
internal static class PrismWorkflowServer
{
    private static readonly Lazy<Task<PostgresFixture>> _server = new(StartAsync);

    /// <summary>A new database with the plugin's schema applied, as the migrator applies it.</summary>
    public static async Task<string> CreateDatabaseAsync(CancellationToken cancellationToken)
    {
        var server = await _server.Value.ConfigureAwait(false);
        var database = await server.CreateDatabaseAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        foreach (var script in PrismWorkflowSchema.Schema.Scripts)
        {
            await using var command = new NpgsqlCommand(script.Sql, connection);
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }

        return database;
    }

    /// <summary>The stores' access to a new database, acting as the application role so that the policies apply.</summary>
    public static async Task<PrismWorkflowDatabase> CreateAsync(CancellationToken cancellationToken) =>
        new(new PrismWorkflowDatabaseOptions { ConnectionString = await CreateDatabaseAsync(cancellationToken).ConfigureAwait(false) });

    private static async Task<PostgresFixture> StartAsync()
    {
        var server = new PostgresFixture();
        await server.InitializeAsync().ConfigureAwait(false);
        return server;
    }
}
