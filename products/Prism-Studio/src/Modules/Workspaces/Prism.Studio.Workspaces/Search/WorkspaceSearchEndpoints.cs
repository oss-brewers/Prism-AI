using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Paging;

namespace Prism.Studio.Workspaces.Search;

/// <summary>The search of a workspace (L10, section 8; L09): one route that finds the workspace's objects the caller may read, by name, slug and
/// description, and a run by its identifier. Each module finds its own (<see cref="IWorkspaceSearchSource"/>), under the checks of its own list
/// route and the workspace's row-level security; this service ranks what they found and pages it.</summary>
public sealed class WorkspaceSearchService(IEnumerable<IWorkspaceSearchSource> sources, IWorkspaceContext context)
{
    /// <summary>The longest text searched for.</summary>
    public const int MaximumTextLength = 200;

    /// <summary>The most results of a page, and the number without <c>limit</c>.</summary>
    public const int MaximumLimit = 50, DefaultLimit = 20;

    /// <summary>The most objects of one kind that a source answers, and so the most of one kind a search reaches through its pages.</summary>
    public const int PerKind = 100;

    /// <summary>Searches.</summary>
    /// <param name="q">The text.</param>
    /// <param name="kinds">The kinds wanted, separated by commas; every kind when null or empty.</param>
    /// <param name="cursor">A page's <c>nextCursor</c>; the first page when null.</param>
    /// <param name="limit">The most results; <see cref="DefaultLimit"/> when null.</param>
    /// <param name="ct">Cancels the search.</param>
    public async Task<Result<Page<SearchHit>>> SearchAsync(string? q, string? kinds, string? cursor, int? limit, CancellationToken ct)
    {
        // The search is a member's: a key, an embed token and a service find nothing of a workspace.
        if (context.Principal is not { Kind: PrincipalKind.User } || context.IsKey || context.IsEmbed || context.Role is null)
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only a member searches a workspace.");
        }

        var text = q?.Trim() ?? string.Empty;
        if (text.Length is 0 or > MaximumTextLength)
        {
            return Field("q", $"q is the text to search for, of 1 to {MaximumTextLength} characters.");
        }

        var wanted = new HashSet<string>(StringComparer.Ordinal);
        foreach (var kind in (kinds ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!SearchKinds.All.Contains(kind, StringComparer.Ordinal))
            {
                return Field("kinds", $"'{kind}' is not a kind. The kinds are {string.Join(", ", SearchKinds.All)}.");
            }

            wanted.Add(kind);
        }

        if (limit is < 1 or > MaximumLimit)
        {
            return Field("limit", $"limit is from 1 to {MaximumLimit}.");
        }

        var offset = 0;
        if (cursor is { Length: > 0 } && (!int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out offset) || offset > SearchKinds.All.Count * PerKind))
        {
            return Field("cursor", "cursor is the nextCursor of a page of this search.");
        }

        var search = new WorkspaceSearch(text, wanted, PerKind);
        var found = new List<(SearchHit Hit, int Rank)>();
        foreach (var source in sources)
        {
            if (!source.Kinds.Any(search.Wants))
            {
                continue;
            }

            foreach (var hit in await source.FindAsync(search, ct))
            {
                // A source answers what matches; what it answers is ranked here, once, so that every kind is ranked alike. A run found by its
                // identifier has no name to match and is the text itself.
                if (search.Wants(hit.Kind) && (search.Rank(hit.Name, hit.Slug, hit.Description) ?? (hit.Id.Equals(text, StringComparison.OrdinalIgnoreCase) ? WorkspaceSearch.Exact : null)) is { } rank)
                {
                    found.Add((hit, rank));
                }
            }
        }

        var take = limit ?? DefaultLimit;
        var ordered = found
            .OrderBy(f => f.Rank)
            .ThenBy(f => Order(f.Hit.Kind))
            .ThenBy(f => f.Hit.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(f => f.Hit.Id, StringComparer.Ordinal)
            .Select(f => f.Hit)
            .ToList();
        var page = ordered.Skip(offset).Take(take).ToList();
        return new Page<SearchHit>(page, offset + page.Count < ordered.Count ? (offset + page.Count).ToString(CultureInfo.InvariantCulture) : null);
    }

    private static int Order(string kind)
    {
        for (var at = 0; at < SearchKinds.All.Count; at++)
        {
            if (SearchKinds.All[at] == kind)
            {
                return at;
            }
        }

        return SearchKinds.All.Count;
    }

    private static Error Field(string field, string message) =>
        new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };
}

/// <summary>The route of the search of a workspace.</summary>
public sealed class WorkspaceSearchEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapWorkspaceGroup("search", "Workspaces")
            .MapGet("/", async (WorkspaceSearchService service, string? q, string? kinds, string? cursor, int? limit, CancellationToken ct) =>
                (await service.SearchAsync(q, kinds, cursor, limit, ct)).ToHttpResult())
            .WithName("SearchWorkspace")
            .WithSummary("The workspace's objects the caller may read that match a text by name, slug or description, and a run by its identifier: exact and prefix matches first.")
            .Produces<Page<SearchHit>>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
    }
}
