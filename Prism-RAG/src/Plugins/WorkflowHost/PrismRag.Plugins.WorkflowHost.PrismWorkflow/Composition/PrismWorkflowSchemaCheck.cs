using Npgsql;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Plugins.WorkflowHost.PrismWorkflow.Stores;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Composition;

/// <summary>
/// Refuses to start the Prism Workflow host against a database whose schema <c>prism_workflow</c> is older than this build's: the
/// migrator records each script of <see cref="PrismWorkflowSchema"/> it applies, and the last one must be there.
/// </summary>
public static class PrismWorkflowSchemaCheck
{
    /// <summary>The table the migrator records the plugin's scripts in.</summary>
    public static string HistoryTable => MigrationsHistory.TableFor(PrismWorkflowSchema.Component);

    /// <summary>Throws when the database lacks this build's last script.</summary>
    /// <exception cref="InvalidOperationException">The schema is missing or older than this build's.</exception>
    public static async Task EnsureCurrentAsync(PrismWorkflowDatabase database, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(database);
        var expected = PrismWorkflowSchema.Schema.Scripts[^1].Id;
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            // Two statements: a query that names a table that does not exist fails as it is planned.
            var exists = new NpgsqlCommand($"SELECT to_regclass('\"{HistoryTable}\"') IS NOT NULL", connection);
            await using (exists.ConfigureAwait(false))
            {
                if (await exists.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not true)
                {
                    throw Older(expected);
                }
            }

            var recorded = new NpgsqlCommand($"SELECT count(*) > 0 FROM \"{HistoryTable}\" WHERE migration_id = @expected", connection);
            await using (recorded.ConfigureAwait(false))
            {
                recorded.Parameters.AddWithValue("expected", expected);
                if (await recorded.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) is not true)
                {
                    throw Older(expected);
                }
            }
        }
    }

    private static InvalidOperationException Older(string expected) => new(
        $"The database's schema '{PrismWorkflowSchema.Name}' is older than this build of the Prism Workflow host, which needs the script '{expected}'. Run the migrator first.");
}
