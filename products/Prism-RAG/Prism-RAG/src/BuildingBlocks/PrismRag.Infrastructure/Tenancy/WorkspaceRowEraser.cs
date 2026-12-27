using Npgsql;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Tenancy;

/// <summary>
/// Removes a deleted workspace's rows by <c>workspace_id</c> (design document 02, section 11): from every table that
/// carries the workspace isolation policy, whichever module owns it, so that a table a module adds later is covered
/// without a change here. The session names the workspace as a request of it does, so the policy itself confines every
/// statement to that workspace's rows. A table whose rows others still refer to is tried again after the others, until
/// a pass removes nothing more; the audit log and the messaging tables carry no policy and are kept.
/// </summary>
/// <param name="options">The connection and the application role.</param>
public sealed class WorkspaceRowEraser(PersistenceOptions options)
{
    /// <summary>The tables the eraser removes rows from: those with the workspace isolation policy, in the current schema.</summary>
    public const string TablesQuery = $"""
        SELECT DISTINCT c.relname,
               CASE WHEN EXISTS (SELECT 1 FROM pg_attribute a WHERE a.attrelid = c.oid AND a.attname = 'workspace_id' AND NOT a.attisdropped)
                    THEN 'workspace_id' ELSE 'tenant_id' END
        FROM pg_policy p
        JOIN pg_class c ON c.oid = p.polrelid
        JOIN pg_namespace n ON n.oid = c.relnamespace
        WHERE p.polname = '{PostgresDialect.WorkspacePolicy}' AND n.nspname = current_schema() AND NOT c.relispartition
        ORDER BY c.relname
        """;

    /// <summary>Removes the workspace's rows; the number removed, by table. It can run again: a second run removes nothing.</summary>
    /// <exception cref="InvalidOperationException">Rows of some tables are still referred to after every other table is empty.</exception>
    public async Task<IReadOnlyDictionary<string, int>> EraseAsync(WorkspaceId workspace, CancellationToken cancellationToken)
    {
        if (workspace.IsEmpty)
        {
            throw new ArgumentException("Name the workspace whose rows are removed.", nameof(workspace));
        }

        var connection = new NpgsqlConnection(options.ConnectionString);
        await using (connection.ConfigureAwait(false))
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            // Each table with the column its rows are a tenant's by: workspace_id, or tenant_id for the tables of C4 on (L02).
            var columns = new Dictionary<string, string>(StringComparer.Ordinal);
            var tables = new List<string>();
            var list = new NpgsqlCommand(TablesQuery, connection);
            await using (list.ConfigureAwait(false))
            {
                var reader = await list.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        tables.Add(reader.GetString(0));
                        columns[reader.GetString(0)] = reader.GetString(1);
                    }
                }
            }

            // From here on the session acts in the workspace, as the application, so the policy confines every delete to it.
            var scope = new NpgsqlCommand(PostgresDialect.Instance.SessionScope(options.ApplicationRole, "workspace", "scope"), connection);
            await using (scope.ConfigureAwait(false))
            {
                scope.Parameters.AddWithValue("workspace", workspace.Value.ToString());
                scope.Parameters.AddWithValue("scope", string.Empty);
                await scope.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            var removed = new Dictionary<string, int>(StringComparer.Ordinal);
            var left = tables;
            while (left.Count > 0)
            {
                var blocked = new List<string>();
                foreach (var table in left)
                {
                    var delete = new NpgsqlCommand($"DELETE FROM \"{SqlIdentifier.Require(table, nameof(table))}\" WHERE \"{SqlIdentifier.Require(columns[table], nameof(columns))}\" = @workspace", connection);
                    await using (delete.ConfigureAwait(false))
                    {
                        delete.Parameters.AddWithValue("workspace", workspace.Value);
                        try
                        {
                            removed[table] = removed.GetValueOrDefault(table) + await delete.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
                        }
                        catch (PostgresException exception) when (exception.SqlState == PostgresErrorCodes.ForeignKeyViolation)
                        {
                            blocked.Add(table);
                        }
                    }
                }

                if (blocked.Count == left.Count)
                {
                    throw new InvalidOperationException($"The rows of workspace {workspace} in {string.Join(", ", blocked)} are still referred to by rows of other tables.");
                }

                left = blocked;
            }

            return removed;
        }
    }
}
