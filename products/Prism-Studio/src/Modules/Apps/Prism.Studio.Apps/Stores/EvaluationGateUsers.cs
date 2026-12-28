using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Apps.Stores;

/// <summary>The apps whose gate names an evaluation set, from <c>apps.evaluation_gates</c> under the workspace's row-level security.</summary>
public sealed class PostgreSqlEvaluationGateUsers(StudioDataSource source) : IEvaluationGateUsers
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<string>> AppsGatedByAsync(WorkspaceId workspace, Guid set, CancellationToken ct)
    {
        var slugs = new List<string>();
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT slug FROM prism_studio.apps WHERE workspace_id = @w AND @set = ANY(evaluation_gates) ORDER BY slug");
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("set", set);
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            slugs.Add(reader.GetString(0));
        }

        return slugs;
    }
}
