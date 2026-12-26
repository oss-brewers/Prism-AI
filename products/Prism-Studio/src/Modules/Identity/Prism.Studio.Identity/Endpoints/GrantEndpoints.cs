using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel;

namespace Prism.Studio.Identity.Endpoints;

/// <summary>
/// The explicit grants of each kind of shareable resource (FR-ID-024; design document 07, section 3.1), under the
/// resource's own path: <c>GET</c> and <c>POST /api/v1/{resources}/{id}/grants</c>, <c>DELETE …/grants/{grantId}</c>. Who
/// may change a resource's sharing scope manages its grants: its owner with the Editor role or above, and the workspace's
/// owners and admins, or a holder of an admin grant on it. <c>GET /api/v1/groups</c> lists the platform's groups a grant
/// can name, for the workspace's editors.
/// </summary>
internal static class GrantEndpoints
{
    // The kind, its route's prefix and its route value, as each module names them.
    private static readonly (string Kind, string Prefix, string RouteValue, string Tag)[] _kinds =
    [
        (GrantableResources.Dataset, "/api/v1/datasets", "datasetId", "Datasets"),
        (GrantableResources.Agent, "/api/v1/agents", "agentId", "Agents"),
        (GrantableResources.Pipeline, "/api/v1/pipelines", "pipelineId", "Pipelines"),
        (GrantableResources.Memory, "/api/v1/memories", "memoryId", "Memories"),
        (GrantableResources.SearchApp, "/api/v1/search-apps", "searchAppId", "Search apps"),
    ];

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        foreach (var (kind, prefix, routeValue, tag) in _kinds)
        {
            var name = Name(kind);
            // Memories and search apps take their id as a guid, as their own routes do.
            var template = routeValue is "searchAppId" or "memoryId" ? $"{prefix}/{{{routeValue}:guid}}/grants" : $"{prefix}/{{{routeValue}}}/grants";
            var grants = endpoints.MapGroup(template).WithTags(tag).Protected()
                .RequirePermission(Permission.Delete, resourceKind: kind);
            var (list, grant, revoke) = Handlers(kind, routeValue);
            grants.MapGet("/", list).WithName($"List{name}Grants").Produces<IReadOnlyList<ResourceGrantDto>>();
            grants.MapPost("/", grant).WithName($"Grant{name}").Produces<ResourceGrantDto>().Audited("resource.grant", kind, routeValue);
            grants.MapDelete("/{grantId}", revoke).WithName($"Revoke{name}Grant").Produces(StatusCodes.Status204NoContent).Audited("resource.revoke_grant", kind, routeValue);
        }

        endpoints.MapGroup("/api/v1/groups").WithTags("Groups").Protected()
            .MapGet("/", (string? search, ResourceGrantService service, HttpContext context) => GroupsAsync(search, service, context))
            .WithName("ListGrantableGroups").Produces<IReadOnlyList<GrantableGroupDto>>()
            .RequirePermission(Permission.Create);
    }

    // The handlers of a kind, each binding the route value that names its resource, so that the API description names it.
    private static (Delegate List, Delegate Grant, Delegate Revoke) Handlers(string kind, string routeValue) => routeValue switch
    {
        "datasetId" => (
            ([FromRoute(Name = "datasetId")] string resource, HttpContext context, ResourceGrantService service) => ListAsync(kind, routeValue, context, service),
            ([FromRoute(Name = "datasetId")] string resource, ResourceGrantRequest request, HttpContext context, ResourceGrantService service) => GrantAsync(kind, routeValue, request, context, service),
            ([FromRoute(Name = "datasetId")] string resource, string grantId, HttpContext context, ResourceGrantService service) => RevokeAsync(kind, routeValue, grantId, context, service)),
        "agentId" => (
            ([FromRoute(Name = "agentId")] string resource, HttpContext context, ResourceGrantService service) => ListAsync(kind, routeValue, context, service),
            ([FromRoute(Name = "agentId")] string resource, ResourceGrantRequest request, HttpContext context, ResourceGrantService service) => GrantAsync(kind, routeValue, request, context, service),
            ([FromRoute(Name = "agentId")] string resource, string grantId, HttpContext context, ResourceGrantService service) => RevokeAsync(kind, routeValue, grantId, context, service)),
        "pipelineId" => (
            ([FromRoute(Name = "pipelineId")] string resource, HttpContext context, ResourceGrantService service) => ListAsync(kind, routeValue, context, service),
            ([FromRoute(Name = "pipelineId")] string resource, ResourceGrantRequest request, HttpContext context, ResourceGrantService service) => GrantAsync(kind, routeValue, request, context, service),
            ([FromRoute(Name = "pipelineId")] string resource, string grantId, HttpContext context, ResourceGrantService service) => RevokeAsync(kind, routeValue, grantId, context, service)),
        "memoryId" => (
            ([FromRoute(Name = "memoryId")] string resource, HttpContext context, ResourceGrantService service) => ListAsync(kind, routeValue, context, service),
            ([FromRoute(Name = "memoryId")] string resource, ResourceGrantRequest request, HttpContext context, ResourceGrantService service) => GrantAsync(kind, routeValue, request, context, service),
            ([FromRoute(Name = "memoryId")] string resource, string grantId, HttpContext context, ResourceGrantService service) => RevokeAsync(kind, routeValue, grantId, context, service)),
        _ => (
            ([FromRoute(Name = "searchAppId")] string resource, HttpContext context, ResourceGrantService service) => ListAsync(kind, routeValue, context, service),
            ([FromRoute(Name = "searchAppId")] string resource, ResourceGrantRequest request, HttpContext context, ResourceGrantService service) => GrantAsync(kind, routeValue, request, context, service),
            ([FromRoute(Name = "searchAppId")] string resource, string grantId, HttpContext context, ResourceGrantService service) => RevokeAsync(kind, routeValue, grantId, context, service)),
    };

    private static async Task<IResult> ListAsync(string kind, string routeValue, HttpContext context, ResourceGrantService service) =>
        Results.Ok(await service.ListAsync(await KeyAsync(kind, routeValue, context).ConfigureAwait(false), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> GrantAsync(string kind, string routeValue, ResourceGrantRequest request, HttpContext context, ResourceGrantService service) =>
        (await service.GrantAsync(await KeyAsync(kind, routeValue, context).ConfigureAwait(false), request, context.RequestAborted).ConfigureAwait(false)).Match(Results.Ok, error => error.ToProblem());

    private static async Task<IResult> RevokeAsync(string kind, string routeValue, string grantId, HttpContext context, ResourceGrantService service)
    {
        if (!Guid.TryParse(grantId, out var id))
        {
            return Error.NotFound(GrantErrorCodes.NotFound, "The grant does not exist.").ToProblem();
        }

        var result = await service.RevokeAsync(await KeyAsync(kind, routeValue, context).ConfigureAwait(false), id, context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure ? result.Error.ToProblem() : Results.NoContent();
    }

    private static async Task<IResult> GroupsAsync(string? search, ResourceGrantService service, HttpContext context) =>
        Results.Ok(await service.GroupsAsync(search, context.RequestAborted).ConfigureAwait(false));

    // The resource as the permission filter resolved it from the route, so that a grant keeps the id the permission
    // service is asked about, whatever form of it the route was given.
    private static async Task<ResourceKey> KeyAsync(string kind, string routeValue, HttpContext context)
    {
        var resolver = context.RequestServices.GetServices<IResourceRefResolver>().First(candidate => candidate.Kind == kind);
        var resource = await resolver.ResolveAsync(context, context.RequestAborted).ConfigureAwait(false);
        return new ResourceKey(kind, resource?.Id ?? context.Request.RouteValues[routeValue]?.ToString() ?? string.Empty);
    }

    private static string Name(string kind) => string.Concat(kind.Split('_').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
}
