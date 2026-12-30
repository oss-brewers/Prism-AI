using Prism.Studio.Apps.Domain;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Management;

/// <summary>The Apps module's part of the search of a workspace (L10, section 8): the apps whose slug or name matches the text, each under the
/// check of the apps' list route (<see cref="AppService.ListAsync"/>): an app the caller may read or use (L08, section 3.2). The rows are read
/// under the workspace's row-level security.</summary>
public sealed class AppSearchSource(StudioDataSource source, IWorkspaceContext context, IPermissionService permissions) : IWorkspaceSearchSource
{
    /// <inheritdoc />
    public IReadOnlyList<string> Kinds { get; } = [SearchKinds.App];

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SearchHit>> FindAsync(WorkspaceSearch search, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(search);
        if (context.Principal is null || !search.Wants(SearchKinds.App))
        {
            return [];
        }

        List<AppRecord> rows;
        await using (var tx = await source.BeginForAsync(context.RequireWorkspace(), ct))
        {
            rows = await AppRecords.ListAsync(tx, null, ct);
        }

        var hits = new List<SearchHit>();
        foreach (var row in rows)
        {
            if (hits.Count >= search.Limit)
            {
                break;
            }

            if (search.Rank(row.App.Name, row.App.Slug) is null || !await AppRecords.VisibleAsync(context, permissions, row.App, ct))
            {
                continue;
            }

            hits.Add(new SearchHit(SearchKinds.App, row.App.Id.ToString("D"), row.App.Name)
            {
                Slug = row.App.Slug,
                Type = AppKinds.Name(row.App.Kind),
                Design = new SearchReference { Id = row.App.DesignId.ToString("D"), Slug = row.DesignSlug },
                Solution = new SearchReference { Id = row.App.SolutionId.ToString("D"), Slug = row.SolutionSlug },
                UpdatedAt = row.App.UpdatedAt,
            });
        }

        return hits;
    }
}
