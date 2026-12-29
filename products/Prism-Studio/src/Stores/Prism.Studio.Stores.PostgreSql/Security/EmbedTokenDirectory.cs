namespace Prism.Studio.Stores.PostgreSql.Security;

/// <summary>The workspace of an embed token, found by its lookup prefix across workspaces (L08, section 2: an embed token's workspace is its app's,
/// and the path of a public route does not name one; T9.2). It answers the workspace of an active workspace and nothing else: the token itself is
/// compared, and its app and origins read, in that workspace's own scope. The prefix is unique across workspaces (0010).</summary>
public sealed class EmbedTokenDirectory(StudioDataSource source)
{
    /// <summary>The workspace whose token has the prefix, while the workspace is active; null otherwise.</summary>
    public async ValueTask<WorkspaceId?> WorkspaceOfAsync(string prefix, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(prefix);

        // Read through the infrastructure's transaction, which sees every workspace without opening an audited system scope: every request of a
        // public route asks it, and the answer is a workspace's identifier alone.
        await using var tx = await source.BeginInfrastructureAsync(ct);
        await using var read = tx.Command("""
            SELECT e.workspace_id FROM prism_studio.embed_tokens e JOIN prism_studio.workspaces w ON w.id = e.workspace_id
             WHERE e.prefix = @p AND w.state = 'active'
            """);
        read.Parameters.AddWithValue("p", prefix);
        return await read.ExecuteScalarAsync(ct) is string workspace ? new WorkspaceId(workspace) : null;
    }
}
