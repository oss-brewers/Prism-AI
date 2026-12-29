using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Prism.Studio.Apps.Chat;
using Prism.Studio.Apps.Public;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Streams;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Limits;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Search;

/// <summary>The routes of search apps (T10.6; L07, section 11; design 08, section 2.4): <c>GET …/apps/{app}/search?q=</c> for a member or a key, and
/// <c>GET /public/apps/{token}/search?q=</c> for the visitor of an embed token, which reaches the token's one app. Each answers the search's event
/// stream: the results first, then each section of the first page as its own part.</summary>
public sealed class SearchEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var apps = endpoints.MapWorkspaceGroup("apps/{app}", "Apps");
        apps.MapGet("/search", (HttpContext http, string app, string? q, int? page, SearchRoutes routes, CancellationToken ct) => routes.SearchAsync(http, app, q, page, ct))
            .WithName("SearchApp").WithSummary("A search of a search app: the event stream of its results, then of its summary, related searches and mind map on the first page.")
            .Produces(StatusCodes.Status200OK, contentType: SseWriter.ContentType).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status429TooManyRequests);

        var embedded = endpoints.MapApiGroup("public/apps/{token}", "Public").Protected();
        embedded.MapGet("/search", (HttpContext http, string token, string? q, int? page, SearchRoutes routes, CancellationToken ct) => routes.PublicSearchAsync(http, q, page, ct))
            .WithName("SearchPublicApp").WithSummary("A visitor's search of the search app an embed token opens, as the app's own principal and within its layer.")
            .Produces(StatusCodes.Status200OK, contentType: SseWriter.ContentType).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status429TooManyRequests);
    }
}

/// <summary>The handlers of the search routes: each opens the app for the caller, checks the query and streams the search; a visitor's counts against
/// the app's limits (L08, section 6).</summary>
public sealed class SearchRoutes(IWorkspaceContext workspace, SearchService search, StreamLimits limits, IHostApplicationLifetime lifetime, TimeProvider time,
    PublicVisitors visitors, IRateLimiter? limiter = null)
{
    /// <summary>A member's or a key's search.</summary>
    public async Task<IResult> SearchAsync(HttpContext http, string app, string? q, int? page, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (SearchService.Check(q, page ?? 1) is { } problem)
        {
            return problem.ToProblem();
        }

        var caller = ChatRoutes.CallerOf(workspace);
        var opened = await search.OpenAsync(caller, app, ct);
        return opened.IsFailure ? opened.Error!.ToProblem() : await StreamAsync(http, opened.Value!, q!, page ?? 1, caller.Principal.Subject, ct);
    }

    /// <summary>A visitor's search of the embed token's one app.</summary>
    public async Task<IResult> PublicSearchAsync(HttpContext http, string? q, int? page, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(http);
        if (!workspace.IsEmbed || workspace.KeyApps is not [var appId])
        {
            return StudioErrors.Create(StudioErrors.AuthRequired, "The credential is not valid.").ToProblem();
        }

        if (SearchService.Check(q, page ?? 1) is { } problem)
        {
            return problem.ToProblem();
        }

        var principal = workspace.RequirePrincipal();
        var visitor = visitors.Find(http, principal.Subject["embed:".Length..]);
        var caller = ChatRoutes.CallerOf(workspace) with { Visitor = visitor };
        if (limiter is not null)
        {
            var whole = await limiter.TryAcquireAsync(RateLimit.App, appId.ToString("N"), ct);
            if (!whole.Admitted)
            {
                return whole.ToError("of the app").ToProblem();
            }

            var one = await limiter.TryAcquireAsync(RateLimit.AppCaller, AppRunner.CallerLimitKey(appId, caller), ct);
            if (!one.Admitted)
            {
                return one.ToError("of the app by one visitor").ToProblem();
            }
        }

        var opened = await search.OpenAsync(caller, appId.ToString(), ct);
        return opened.IsFailure ? opened.Error!.ToProblem() : await StreamAsync(http, opened.Value!, q!, page ?? 1, "visitor:" + (visitor ?? principal.Subject), ct);
    }

    private async Task<IResult> StreamAsync(HttpContext http, SearchOpened opened, string q, int page, string owner, CancellationToken ct)
    {
        using var place = limits.TryEnter(owner, out var refusal);
        if (place is null)
        {
            return refusal!.ToProblem();
        }

        try
        {
            await SseWriter.StreamAsync(http.Response, search.SearchAsync(opened, q, page, ct), time, lifetime.ApplicationStopping, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The person left; nothing is kept of a search.
        }

        return Results.Empty;
    }
}
