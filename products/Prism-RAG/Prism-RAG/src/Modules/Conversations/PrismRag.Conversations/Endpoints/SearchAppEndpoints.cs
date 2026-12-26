using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;
using PrismRag.Conversations.Application;
using PrismRag.Conversations.Completions;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Domain;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;

namespace PrismRag.Conversations.Endpoints;

/// <summary>
/// The routes of the search apps (FR-SRCH-001…004): the apps; a search, streamed as one section after another; the
/// publishing and the embed tokens; and the public routes an embed token opens for the app it names. Every member reads
/// and searches the apps they can see; editors and above create apps; an app is changed by its owner, or by editors and
/// above when it is shared; deleting it or changing its sharing is its owner's or the workspace's owners' and admins'. A
/// key needs <c>chat:use</c>.
/// </summary>
internal sealed class SearchAppEndpointModule : IEndpointModule
{
    private const string Kind = SearchAppResources.SearchApp;

    private const string RouteValue = SearchAppResources.RouteValue;

    private const string Embedded = "An embed token opens it; the handler serves only the public search app the token names.";

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var scope = ConversationsEndpointModule.ChatScope;
        var apps = endpoints.MapApiGroup("search-apps", "Conversations").Protected();
        apps.MapGet("/", async (SearchApps searchApps, HttpContext context) => (await searchApps.ListAsync(context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("ListSearchApps").Produces<IReadOnlyList<SearchAppDto>>().RequirePermission(Permission.Read, scope);
        apps.MapPost("/", async (SearchAppRequest request, SearchApps searchApps, HttpContext context) =>
                (await searchApps.CreateAsync(request, context.RequestAborted).ConfigureAwait(false))
                    .Match(app => Results.Created(new Uri($"/api/v1/search-apps/{app.Id}", UriKind.Relative), app), error => error.ToProblem()))
            .WithName("CreateSearchApp").Produces<SearchAppDto>(StatusCodes.Status201Created).RequirePermission(Permission.Create, scope).Audited("search_app.create");
        apps.MapGet("/{searchAppId:guid}", async (Guid searchAppId, SearchApps searchApps, HttpContext context) => (await searchApps.GetAsync(searchAppId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("GetSearchApp").Produces<SearchAppDto>().RequirePermission(Permission.Read, scope, Kind);
        apps.MapPut("/{searchAppId:guid}", async (Guid searchAppId, SearchAppRequest request, SearchApps searchApps, HttpContext context) =>
                (await searchApps.UpdateAsync(searchAppId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("UpdateSearchApp").Produces<SearchAppDto>().RequirePermission(Permission.Edit, scope, Kind).Audited("search_app.update", Kind, RouteValue);
        apps.MapDelete("/{searchAppId:guid}", async (Guid searchAppId, SearchApps searchApps, HttpContext context) =>
                (await searchApps.DeleteAsync(searchAppId, context.RequestAborted).ConfigureAwait(false)).Match(() => Results.NoContent(), error => error.ToProblem()))
            .WithName("DeleteSearchApp").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.Delete, scope, Kind).Audited("search_app.delete", Kind, RouteValue);
        apps.MapPost("/{searchAppId:guid}/search", async (Guid searchAppId, SearchQueryRequest request, SearchApps searchApps, SearchService search, IOptions<CompletionOptions> options, HttpContext context) =>
                await SearchAsync(await searchApps.FindAsync(searchAppId, context.RequestAborted).ConfigureAwait(false), request, search, options.Value, context).ConfigureAwait(false))
            .WithName("Search").ProducesAlternate<RouteHandlerBuilder, SearchEvent>(StatusCodes.Status200OK, "text/event-stream").RequirePermission(Permission.Read, scope, Kind).InClass(EndpointClass.Inference);

        apps.MapGet("/{searchAppId:guid}/publishing", async (Guid searchAppId, SearchApps searchApps, HttpContext context) =>
                (await searchApps.PublishingAsync(searchAppId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("GetSearchAppPublishing").Produces<SearchAppPublishSettingsDto>().RequirePermission(Permission.Read, scope, Kind);
        apps.MapPut("/{searchAppId:guid}/publishing", async (Guid searchAppId, SearchAppPublishSettingsDto settings, SearchApps searchApps, HttpContext context) =>
                (await searchApps.SetPublishingAsync(searchAppId, settings, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("SetSearchAppPublishing").Produces<SearchAppPublishSettingsDto>().RequirePermission(Permission.Edit, scope, Kind).Audited("search_app.publishing", Kind, RouteValue);
        apps.MapPost("/{searchAppId:guid}/embed-tokens", async (Guid searchAppId, IssueSearchAppEmbedTokenRequest request, SearchApps searchApps, HttpContext context) =>
                (await searchApps.IssueAsync(searchAppId, request, context.RequestAborted).ConfigureAwait(false))
                    .Match(issued => Results.Created(new Uri($"/api/v1/search-apps/{searchAppId}/embed-tokens/{issued.Id}", UriKind.Relative), issued), error => error.ToProblem()))
            .WithName("IssueSearchAppEmbedToken").Produces<IssuedEmbedTokenResponse>(StatusCodes.Status201Created).RequirePermission(Permission.Edit, scope, Kind).Audited("embed_token.issue", Kind, RouteValue);
        apps.MapDelete("/{searchAppId:guid}/embed-tokens/{tokenId:guid}", async (Guid searchAppId, Guid tokenId, SearchApps searchApps, HttpContext context) =>
                (await searchApps.RevokeAsync(searchAppId, tokenId, context.RequestAborted).ConfigureAwait(false)).Match(() => Results.NoContent(), error => error.ToProblem()))
            .WithName("RevokeSearchAppEmbedToken").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.Edit, scope, Kind).Audited("embed_token.revoke", Kind, RouteValue);

        // What an embed token opens: the public search app it names, and nothing else.
        var embedded = endpoints.MapApiGroup("public/search-apps", "Conversations").Protected();
        embedded.MapGet("/{searchAppId}", async (string searchAppId, SearchApps searchApps, HttpContext context) =>
            {
                var opened = await searchApps.OpenAsync(EmbedGrant.Of(context.User), searchAppId, context.RequestAborted).ConfigureAwait(false);
                return opened.IsFailure ? opened.Error.ToProblem() : Results.Ok(SearchApps.Describe(opened.Value));
            })
            .WithName("GetPublicSearchApp").Produces<PublicSearchAppDto>().AllowAnonymousBecause(Embedded);
        embedded.MapPost("/{searchAppId}/search", async (string searchAppId, SearchQueryRequest request, SearchApps searchApps, SearchService search, IOptions<CompletionOptions> options, HttpContext context) =>
            {
                var opened = await searchApps.OpenAsync(EmbedGrant.Of(context.User), searchAppId, context.RequestAborted).ConfigureAwait(false);
                return opened.IsFailure ? opened.Error.ToProblem() : await SearchAsync(opened.Value, request, search, options.Value, context).ConfigureAwait(false);
            })
            .WithName("PublicSearch").ProducesAlternate<RouteHandlerBuilder, SearchEvent>(StatusCodes.Status200OK, "text/event-stream").AllowAnonymousBecause(Embedded);
    }

    // A search checked, then streamed: the results first, then each generated section.
    private static async Task<IResult> SearchAsync(SearchApp? app, SearchQueryRequest request, SearchService search, CompletionOptions options, HttpContext context)
    {
        if (app is null)
        {
            return SearchApps.NotFound.ToProblem();
        }

        var plan = SearchService.Plan(app, request);
        if (plan.IsFailure)
        {
            return plan.Error.ToProblem();
        }

        context.Response.Headers["X-Accel-Buffering"] = "no";
        var aborted = context.RequestAborted;
        try
        {
            await EventStreams.WriteAsync(context, search.StreamAsync(plan.Value, aborted), options.Heartbeat, aborted).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (aborted.IsCancellationRequested)
        {
            // The client left; nothing is kept of a search.
        }

        return Results.Empty;
    }
}
