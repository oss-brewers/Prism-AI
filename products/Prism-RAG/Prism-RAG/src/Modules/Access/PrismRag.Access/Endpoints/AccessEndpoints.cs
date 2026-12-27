using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Access;
using PrismRag.Access.Application;
using PrismRag.Access.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Access.Endpoints;

/// <summary>
/// The routes of API keys (L09, section 2) and of grants (L09, section 3). Keys are managed with an access token, never
/// with a key; grants on a resource by whoever may change its sharing.
/// </summary>
internal static class AccessEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var keys = endpoints.MapGroup("/api/v1/api-keys").WithTags("API keys").Protected()
            .RequireSignedIn("A user's own keys in the tenant of their token.");
        keys.MapGet("/", ListKeysAsync).WithName("ListApiKeys").Produces<IReadOnlyList<ApiKeyResponse>>();
        keys.MapPost("/", CreateKeyAsync).WithName("CreateApiKey").Produces<CreatedApiKeyResponse>(StatusCodes.Status201Created).Audited("api_key.create", "api_key");
        keys.MapDelete("/{keyId:guid}", RevokeKeyAsync).WithName("RevokeApiKey").Produces(StatusCodes.Status204NoContent).Audited("api_key.revoke", "api_key", "keyId");

        MapGrants(endpoints, GrantableResources.Dataset, "/api/v1/datasets/{datasetId}/grants", "datasetId", "Datasets", "Dataset");
        MapGrants(endpoints, GrantableResources.Memory, "/api/v1/memories/{memoryId:guid}/grants", "memoryId", "Memories", "Memory");
    }

    private static void MapGrants(IEndpointRouteBuilder endpoints, string kind, string template, string routeValue, string tag, string name)
    {
        var grants = endpoints.MapGroup(template).WithTags(tag).Protected().RequirePermission(Permission.Delete, resourceKind: kind);
        grants.MapGet("/", (HttpContext context, ResourceGrantService service) => ListGrantsAsync(kind, routeValue, context, service))
            .WithName($"List{name}Grants").Produces<IReadOnlyList<ResourceGrantDto>>();
        grants.MapPost("/", (ResourceGrantRequest request, HttpContext context, ResourceGrantService service) => GrantAsync(kind, routeValue, request, context, service))
            .WithName($"Grant{name}").Produces<ResourceGrantDto>().Audited("resource.grant", kind, routeValue);
        grants.MapDelete("/{grantId}", (string grantId, HttpContext context, ResourceGrantService service) => RevokeGrantAsync(kind, routeValue, grantId, context, service))
            .WithName($"Revoke{name}Grant").Produces(StatusCodes.Status204NoContent).Audited("resource.revoke_grant", kind, routeValue);
    }

    private static async Task<IResult> ListKeysAsync(HttpContext context, IWorkspaceContext workspace, ApiKeyService keys) =>
        Caller(context, workspace) is { } caller
            ? Results.Ok(await keys.ListAsync(caller.User, caller.Tenant, context.RequestAborted).ConfigureAwait(false))
            : Refusal(context);

    private static async Task<IResult> CreateKeyAsync(CreateApiKeyRequest request, HttpContext context, IWorkspaceContext workspace, ApiKeyService keys)
    {
        if (Caller(context, workspace) is not { } caller)
        {
            return Refusal(context);
        }

        var result = await keys.CreateAsync(caller.User, caller.Tenant, caller.Role, request, context.RequestAborted).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        context.SetAuditTarget(result.Value.Key.Id.ToString());
        return Results.Created(new Uri($"/api/v1/api-keys/{result.Value.Key.Id}", UriKind.Relative), result.Value);
    }

    private static async Task<IResult> RevokeKeyAsync(Guid keyId, HttpContext context, IWorkspaceContext workspace, ApiKeyService keys)
    {
        if (Caller(context, workspace) is not { } caller)
        {
            return Refusal(context);
        }

        var result = await keys.RevokeAsync(caller.User, caller.Tenant, keyId, context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure ? result.Error.ToProblem() : Results.NoContent();
    }

    // A token's user, with a role, in the tenant of the token; a request with a key gets nothing here.
    private static (UserId User, WorkspaceId Tenant, WorkspaceRole Role)? Caller(HttpContext context, IWorkspaceContext workspace) =>
        IsToken(context) && workspace.User is { } user && workspace.Current is { } tenant && workspace.Role is { } role ? (user, tenant, role) : null;

    private static IResult Refusal(HttpContext context) =>
        !IsToken(context)
            ? Error.Forbidden(AccessErrorCodes.TokenRequired, "Manage API keys with an access token, not with a key.").ToProblem()
            : Error.Forbidden(PermissionErrorCodes.Forbidden, "The token carries no role in its tenant.").ToProblem();

    private static bool IsToken(HttpContext context) => context.User.FindFirstValue(PrismRagClaimTypes.Credential) == CredentialKinds.Token;

    private static async Task<IResult> ListGrantsAsync(string kind, string routeValue, HttpContext context, ResourceGrantService service) =>
        Results.Ok(await service.ListAsync(await KeyAsync(kind, routeValue, context).ConfigureAwait(false), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> GrantAsync(string kind, string routeValue, ResourceGrantRequest request, HttpContext context, ResourceGrantService service) =>
        (await service.GrantAsync(await KeyAsync(kind, routeValue, context).ConfigureAwait(false), request, context.RequestAborted).ConfigureAwait(false)).Match(Results.Ok, error => error.ToProblem());

    private static async Task<IResult> RevokeGrantAsync(string kind, string routeValue, string grantId, HttpContext context, ResourceGrantService service)
    {
        if (!Guid.TryParse(grantId, out var id))
        {
            return Error.NotFound(AccessErrorCodes.NotFound, "The grant does not exist.").ToProblem();
        }

        var result = await service.RevokeAsync(await KeyAsync(kind, routeValue, context).ConfigureAwait(false), id, context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure ? result.Error.ToProblem() : Results.NoContent();
    }

    // The resource as the permission filter resolved it from the route, so that a grant keeps the id the authoriser is
    // asked about, whatever form of it the route was given.
    private static async Task<ResourceKey> KeyAsync(string kind, string routeValue, HttpContext context)
    {
        var resolver = context.RequestServices.GetServices<IResourceRefResolver>().First(candidate => candidate.Kind == kind);
        var resource = await resolver.ResolveAsync(context, context.RequestAborted).ConfigureAwait(false);
        return new ResourceKey(kind, resource?.Id ?? context.Request.RouteValues[routeValue]?.ToString() ?? string.Empty);
    }
}
