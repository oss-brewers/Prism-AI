using Prism.Studio.Kernel;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Design.Designs;

/// <summary>The module's resources as a grant names them (L08, sections 3.1 and 3.2): a solution by its identifier or its slug, and a design by its
/// identifier, each with its owner and its sharing as <see cref="SolutionService.ResourceOf(SolutionRow)"/> builds them, a design with its solution
/// as its parent. A deleted solution or design is not found.</summary>
internal sealed class DesignResourceDirectory(StudioDataSource source) : IResourceDirectory
{
    /// <inheritdoc />
    public IReadOnlyCollection<string> Kinds { get; } = [DesignResources.Solution, DesignResources.Design];

    /// <inheritdoc />
    public async ValueTask<ResourceRef?> FindAsync(WorkspaceId workspace, string kind, string id, CancellationToken ct)
    {
        var byId = Guid.TryParse(id, out var key);
        await using var tx = await source.BeginForAsync(workspace, ct);
        if (kind == DesignResources.Solution)
        {
            await using var read = tx.Command($"""
                SELECT s.id, s.owner_user_id, s.sharing_scope FROM prism_studio.solutions s
                 WHERE s.workspace_id = prism_studio.current_workspace() AND s.deleted_at IS NULL AND {(byId ? "s.id = @k" : "s.slug = @k")}
                """);
            read.Parameters.AddWithValue("k", byId ? key : id);
            await using var reader = await read.ExecuteReaderAsync(ct);
            return await reader.ReadAsync(ct) ? Solution(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2)) : null;
        }

        if (kind != DesignResources.Design || !byId)
        {
            return null;
        }

        await using var design = tx.Command("""
            SELECT d.id, d.owner_user_id, d.sharing_scope, s.id, s.owner_user_id, s.sharing_scope
              FROM prism_studio.designs d JOIN prism_studio.solutions s ON s.id = d.solution_id AND s.deleted_at IS NULL
             WHERE d.workspace_id = prism_studio.current_workspace() AND d.deleted_at IS NULL AND d.id = @k
            """);
        design.Parameters.AddWithValue("k", key);
        await using var row = await design.ExecuteReaderAsync(ct);
        return await row.ReadAsync(ct)
            ? new ResourceRef(DesignResources.Design, row.GetGuid(0).ToString("D"))
            {
                Owner = row.GetGuid(1),
                Sharing = Sharing(row.GetString(2)),
                Parent = Solution(row.GetGuid(3), row.GetGuid(4), row.GetString(5)),
            }
            : null;
    }

    private static ResourceRef Solution(Guid id, Guid owner, string sharing) =>
        new(DesignResources.Solution, id.ToString("D")) { Owner = owner, Sharing = Sharing(sharing) };

    private static SharingScope Sharing(string text) => text == "workspace" ? SharingScope.Workspace : SharingScope.Private;
}
