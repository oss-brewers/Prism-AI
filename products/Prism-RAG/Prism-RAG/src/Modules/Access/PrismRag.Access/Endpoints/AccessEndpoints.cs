using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Hosting;
using PrismRag.Access.Application;
using PrismRag.Access.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel;

namespace PrismRag.Access.Endpoints;

/// <summary>
/// The routes of the caller (<c>GET /whoami</c>), of API keys (L09, section 2) and of grants (L09, section 3; L10, section
/// 5). Keys are managed with an access token, or with a key that administers its tenant; grants on a resource by whoever
/// may change its sharing.
/// </summary>
internal static class AccessEndpoints
{
    // The route value each kind of resource that takes grants is named by, for the resolvers of the permission filter.
    private static readonly Dictionary<string, string> _routeValues = new(StringComparer.Ordinal)
    {
        [GrantableResources.Dataset] = "datasetId",
        [GrantableResources.Memory] = "memoryId",
    };

    public static void Map(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapGroup("/rag/v1/whoami").WithTags("Access").Protected()
            .RequireSignedIn("The caller's own principal.")
            .MapGet("/", WhoAmI).WithName("WhoAmI").Produces<WhoAmIResponse>();

        var keys = endpoints.MapGroup("/rag/v1/api-keys").WithTags("API keys").Protected()
            .RequireSignedIn("A caller's own keys in the tenant of their credential; every key of it for an administrator.");
        keys.MapGet("/", ListKeysAsync).WithName("ListApiKeys").Produces<IReadOnlyList<ApiKeyResponse>>();
        keys.MapPost("/", CreateKeyAsync).WithName("CreateApiKey").Produces<CreatedApiKeyResponse>(StatusCodes.Status201Created).Audited("api_key.create", "api_key");
        keys.MapDelete("/{keyId:guid}", RevokeKeyAsync).WithName("RevokeApiKey").Produces(StatusCodes.Status204NoContent).Audited("api_key.revoke", "api_key", "keyId");

        var grants = endpoints.MapGroup("/rag/v1/grants").WithTags("Access").Protected()
            .RequireSignedIn("Whoever may change the resource's sharing, which each call checks for the resource it names.");
        grants.MapPut("/", PutGrantAsync).WithName("PutGrant").Produces<ResourceGrantDto>().Audited("resource.grant", "grant");
        grants.MapDelete("/", DeleteGrantAsync).WithName("DeleteGrant").Produces(StatusCodes.Status204NoContent).Audited("resource.revoke_grant", "grant");

        MapGrants(endpoints, GrantableResources.Dataset, "/rag/v1/datasets/{datasetId}/grants", "datasetId", "Datasets", "Dataset");
        MapGrants(endpoints, GrantableResources.Memory, "/rag/v1/memories/{memoryId:guid}/grants", "memoryId", "Memories", "Memory");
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

    private static IResult WhoAmI(IKnowledgeContext knowledge) =>
        knowledge.Principal is { Kind: not PrincipalKind.System } principal
            ? Results.Ok(new WhoAmIResponse(
                principal.Tenant.ToString(),
                principal.Kind.ToWireName(),
                principal.Subject,
                principal.Groups,
                [.. principal.Permissions.Order(StringComparer.Ordinal)],
                principal.DatasetScope?.Select(dataset => dataset.ToString()).ToList()))
            : Error.Unauthenticated(AccessErrorCodes.CredentialRequired, "Send an access token or an API key as Authorization: Bearer.").ToProblem();

    private static async Task<IResult> ListKeysAsync(HttpContext context, IWorkspaceContext workspace, ApiKeyService keys) =>
        Manager(context, workspace) is { } caller
            ? Results.Ok(await keys.ListAsync(caller, context.RequestAborted).ConfigureAwait(false))
            : Refusal(context);

    private static async Task<IResult> CreateKeyAsync(CreateApiKeyRequest request, HttpContext context, IWorkspaceContext workspace, ApiKeyService keys)
    {
        if (Manager(context, workspace) is not { } caller)
        {
            return Refusal(context);
        }

        var result = await keys.CreateAsync(caller, request, context.RequestAborted).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        context.SetAuditTarget(result.Value.Key.Id.ToString());
        return Results.Created(new Uri($"/rag/v1/api-keys/{result.Value.Key.Id}", UriKind.Relative), result.Value);
    }

    private static async Task<IResult> RevokeKeyAsync(Guid keyId, HttpContext context, IWorkspaceContext workspace, ApiKeyService keys)
    {
        if (Manager(context, workspace) is not { } caller)
        {
            return Refusal(context);
        }

        var result = await keys.RevokeAsync(caller, keyId, context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure ? result.Error.ToProblem() : Results.NoContent();
    }

    // A token's subject with a role, in the tenant of the token; a key only when it administers its tenant.
    private static KeyManager? Manager(HttpContext context, IWorkspaceContext workspace)
    {
        var administers = context.User.HasClaim(PrismRagClaimTypes.Permission, RagPermissions.AdminManage);
        return (IsToken(context) || administers) && workspace.User is { } user && workspace.Current is { } tenant && workspace.Role is { } role
            ? new KeyManager(user, tenant, role, administers)
            : null;
    }

    private static IResult Refusal(HttpContext context) =>
        !IsToken(context)
            ? Error.Forbidden(AccessErrorCodes.TokenRequired, "Manage API keys with an access token, or with a key that holds rag.admin.manage.").ToProblem()
            : Error.Forbidden(PermissionErrorCodes.Forbidden, "The token carries no permission in its tenant.").ToProblem();

    private static bool IsToken(HttpContext context) => context.User.FindFirstValue(PrismRagClaimTypes.Credential) == CredentialKinds.Token;

    private static async Task<IResult> PutGrantAsync(GrantRequest request, HttpContext context, IKnowledgeAuthorizer authorizer, ResourceGrantService service)
    {
        if (request?.Resource is null)
        {
            return new ValidationError("resource", "Name the resource as { \"kind\": \"dataset\", \"id\": \"…\" }.").ToProblem();
        }

        var resource = await AuthorisedAsync(request.Resource.Kind, request.Resource.Id, context, authorizer).ConfigureAwait(false);
        if (resource.IsFailure)
        {
            return resource.Error.ToProblem();
        }

        context.SetAuditTarget($"{resource.Value.Kind}:{resource.Value.Id}");
        return (await service.PutAsync(resource.Value, request.Principal, request.Role, context.RequestAborted).ConfigureAwait(false)).Match(Results.Ok, error => error.ToProblem());
    }

    private static async Task<IResult> DeleteGrantAsync(string? resourceKind, string? resourceId, string? principal, HttpContext context, IKnowledgeAuthorizer authorizer, ResourceGrantService service)
    {
        var resource = await AuthorisedAsync(resourceKind, resourceId, context, authorizer).ConfigureAwait(false);
        if (resource.IsFailure)
        {
            return resource.Error.ToProblem();
        }

        context.SetAuditTarget($"{resource.Value.Kind}:{resource.Value.Id}");
        var result = await service.RevokeAsync(resource.Value, principal, context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure ? result.Error.ToProblem() : Results.NoContent();
    }

    // The resource a body or a query names, found by its kind's resolver as a route would name it, when the caller may
    // change its sharing; a resource the caller may not see does not exist for them.
    private static async Task<Result<ResourceKey>> AuthorisedAsync(string? kind, string? id, HttpContext context, IKnowledgeAuthorizer authorizer)
    {
        if (kind is null || !_routeValues.TryGetValue(kind, out var routeValue))
        {
            return new ValidationError("resource.kind", $"A grant is on one of {string.Join(", ", GrantableResources.All)}.");
        }

        if (string.IsNullOrWhiteSpace(id))
        {
            return new ValidationError("resource.id", "Name the resource's id.");
        }

        context.Request.RouteValues[routeValue] = id;
        var resolver = context.RequestServices.GetServices<IResourceRefResolver>().FirstOrDefault(candidate => candidate.Kind == kind);
        var resource = resolver is null ? null : await resolver.ResolveAsync(context, context.RequestAborted).ConfigureAwait(false);
        if (resource is null)
        {
            return AccessErrors.NotFound;
        }

        var allowed = AccessErrors.Of(await authorizer.DecideAsync(Permission.Delete, resource, scope: null, context.RequestAborted).ConfigureAwait(false));
        return allowed.IsFailure ? allowed.Error : new ResourceKey(kind, resource.Id);
    }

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
