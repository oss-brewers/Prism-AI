namespace Prism.Studio.Stores.PostgreSql;

/// <summary>The rows of <c>prism_studio.resource_grants</c> that name a resource (L02, section 3), for the module that deletes it: a resource's
/// grants go with it, in the transaction that deletes it, so that no grant names what is not there.</summary>
public static class ResourceGrantRows
{
    /// <summary>Removes the grants on resources of one kind, by the identifiers the grants store; how many it removed.</summary>
    /// <param name="tx">The transaction that deletes the resources.</param>
    /// <param name="workspace">The workspace.</param>
    /// <param name="kind">The resources' kind, as <c>resource_kind</c> holds it.</param>
    /// <param name="ids">The resources' identifiers, as <c>resource_id</c> holds them.</param>
    /// <param name="ct">Cancellation.</param>
    public static async ValueTask<int> RemoveAsync(StudioTransaction tx, WorkspaceId workspace, string kind, IReadOnlyCollection<string> ids, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(tx);
        ArgumentNullException.ThrowIfNull(ids);
        if (ids.Count == 0)
        {
            return 0;
        }

        await using var delete = tx.Command("DELETE FROM prism_studio.resource_grants WHERE workspace_id = @w AND resource_kind = @k AND resource_id = ANY(@ids)");
        delete.Parameters.AddWithValue("w", workspace.Value);
        delete.Parameters.AddWithValue("k", kind);
        delete.Parameters.AddWithValue("ids", ids.ToArray());
        return await delete.ExecuteNonQueryAsync(ct);
    }
}
