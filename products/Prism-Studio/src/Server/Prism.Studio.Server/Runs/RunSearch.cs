using Prism.Studio.Workspaces;

namespace Prism.Studio.Server.Runs;

/// <summary>The run routes' part of the search of a workspace (L10, section 8): a run by its identifier, when the caller may read it as
/// <c>GET /runs/{run}</c> reads it (<see cref="RunRoutes.ResolveAsync"/>): the runs they started, and those of the apps whose runs they read.
/// A run has no name: only its whole identifier finds it.</summary>
internal sealed class RunSearchSource(RunRoutes runs) : IWorkspaceSearchSource
{
    /// <inheritdoc />
    public IReadOnlyList<string> Kinds { get; } = [SearchKinds.Run];

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SearchHit>> FindAsync(WorkspaceSearch search, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(search);
        var text = search.Text;
        if (!search.Wants(SearchKinds.Run) || !text.StartsWith("run_", StringComparison.Ordinal) || text.Length > 128 || text.Any(char.IsWhiteSpace))
        {
            return [];
        }

        var resolved = await runs.ResolveAsync(text, ct);
        if (resolved.IsFailure)
        {
            return [];
        }

        var (link, app, _) = resolved.Value;
        return
        [
            new SearchHit(SearchKinds.Run, link.Run.Value, link.Run.Value)
            {
                Type = link.FinalStatus is { } final ? RunRoutes.FinalStatusOf(final) : null,
                App = app is null ? null : new SearchReference { Id = app.Id.ToString("D"), Slug = app.Slug, Name = app.Name },
                UpdatedAt = link.StartedAt,
            },
        ];
    }
}
