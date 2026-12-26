using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Identity.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Api;

/// <summary>
/// What a route of the API requires of its caller (design document 07, section 3.2). Every route under the API's
/// prefixes declares one, which a test checks: anonymous with a reason, signed in with a reason, a permission, a
/// platform administrator, or a provisioning token.
/// </summary>
public abstract record EndpointSecurity;

/// <summary>The route needs no credential, for the reason given.</summary>
/// <param name="Reason">Why nobody needs to be signed in.</param>
public sealed record AnonymousEndpoint(string Reason) : EndpointSecurity;

/// <summary>The route needs a signed-in caller acting on their own things, which its handler checks.</summary>
/// <param name="Reason">What the caller acts on.</param>
public sealed record SignedInEndpoint(string Reason) : EndpointSecurity;

/// <summary>
/// The route needs an identity provider's provisioning token (FR-ID-007), and nothing else opens it: the SCIM endpoints.
/// </summary>
/// <param name="Reason">What the identity provider does there.</param>
public sealed record ProvisioningEndpoint(string Reason) : EndpointSecurity
{
    /// <summary>The authorization policy of the routes.</summary>
    public const string Policy = "PrismRag.Provisioning";
}

/// <summary>The route needs a permission on a resource, which <see cref="PermissionEndpointFilter"/> checks before the handler runs.</summary>
/// <param name="Permission">The permission.</param>
/// <param name="Scope">The scope a key must hold; null for routes only keys with <c>admin</c> may call.</param>
/// <param name="ResourceKind">The kind of the resource, which names its <see cref="IResourceRefResolver"/>; the workspace by default.</param>
public sealed record PermissionEndpoint(Permission Permission, string? Scope, string ResourceKind) : EndpointSecurity;

/// <summary>Finds the resource a request is about, with its owner and sharing scope. A module registers one per kind of resource.</summary>
public interface IResourceRefResolver
{
    /// <summary>The kind of resource it resolves.</summary>
    string Kind { get; }

    /// <summary>The resource the request names, or null when it names none that exists.</summary>
    ValueTask<ResourceRef?> ResolveAsync(HttpContext context, CancellationToken cancellationToken);
}

/// <summary>
/// Whether the caller may read a document by its access list (FR-CON-011; design document 07, section 3.3). The Knowledge
/// module registers it; <see cref="PermissionEndpointFilter"/> asks it for every route that names a
/// <c>{documentId}</c>, after the permission on the route's resource, and answers 404 when it says no.
/// </summary>
public interface IDocumentReadCheck
{
    /// <summary>The route value that names a document.</summary>
    const string RouteValue = "documentId";

    /// <summary>Whether the caller may read the document; true for an id that names no document the workspace holds.</summary>
    ValueTask<bool> MayReadAsync(string documentId, CancellationToken cancellationToken);
}

/// <summary>
/// The workspace itself: the one the route names in <c>{workspaceId}</c>, or else the one the request acts in.
/// </summary>
public sealed class WorkspaceResourceResolver : IResourceRefResolver
{
    /// <summary>The route value that names a workspace.</summary>
    public const string RouteValue = "workspaceId";

    /// <inheritdoc />
    public string Kind => ResourceRef.WorkspaceKind;

    /// <inheritdoc />
    public ValueTask<ResourceRef?> ResolveAsync(HttpContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Request.RouteValues.TryGetValue(RouteValue, out var named))
        {
            return ValueTask.FromResult(WorkspaceId.TryParse(named?.ToString(), out var workspace) ? ResourceRef.ForWorkspace(workspace) : null);
        }

        var current = context.RequestServices.GetRequiredService<IKnowledgeContext>().Current;
        return ValueTask.FromResult(current is { } acting ? ResourceRef.ForWorkspace(acting) : null);
    }
}

/// <summary>
/// Checks the permission a route declares before its handler runs: resolves the resource, asks the permission
/// service, and answers 403, or 404 where the caller may not know the resource exists.
/// </summary>
public sealed class PermissionEndpointFilter : IEndpointFilter
{
    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var http = context.HttpContext;
        var required = http.GetEndpoint()?.Metadata.GetMetadata<PermissionEndpoint>()
            ?? throw new InvalidOperationException("The permission filter runs only on routes that declare a permission.");
        var resolver = http.RequestServices.GetServices<IResourceRefResolver>().FirstOrDefault(candidate => candidate.Kind == required.ResourceKind)
            ?? throw new InvalidOperationException($"No resolver is registered for the resource kind '{required.ResourceKind}'.");
        var resource = await resolver.ResolveAsync(http, http.RequestAborted).ConfigureAwait(false);
        var decision = resource is null
            ? PermissionDecision.DenyNotFound
            : await http.RequestServices.GetRequiredService<IKnowledgeAuthorizer>().DecideAsync(required.Permission, resource, required.Scope, http.RequestAborted).ConfigureAwait(false);

        // A document its access list keeps from the caller does not exist for them, whatever the route does with it.
        if (decision == PermissionDecision.Allow
            && http.Request.RouteValues.TryGetValue(IDocumentReadCheck.RouteValue, out var document) && document?.ToString() is { Length: > 0 } named
            && http.RequestServices.GetService<IDocumentReadCheck>() is { } documents
            && !await documents.MayReadAsync(named, http.RequestAborted).ConfigureAwait(false))
        {
            decision = PermissionDecision.DenyNotFound;
        }

        return decision switch
        {
            PermissionDecision.Allow => await next(context).ConfigureAwait(false),
            PermissionDecision.DenyForbidden => Error.Forbidden(PermissionErrorCodes.Forbidden, "Your role, or your key's scope, does not allow this.").ToProblem(),
            _ => Error.NotFound(PermissionErrorCodes.NotFound, "The resource does not exist, or you cannot see it.").ToProblem(),
        };
    }
}

/// <summary>Declares what a route requires.</summary>
public static class EndpointSecurityExtensions
{
    /// <summary>The route needs no credential.</summary>
    public static TBuilder AllowAnonymousBecause<TBuilder>(this TBuilder builder, string reason)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return builder.AllowAnonymous().WithMetadata(new AnonymousEndpoint(reason));
    }

    /// <summary>The route needs a signed-in caller acting on their own things.</summary>
    public static TBuilder RequireSignedIn<TBuilder>(this TBuilder builder, string reason)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return builder.RequireAuthorization().WithMetadata(new SignedInEndpoint(reason));
    }

    /// <summary>The route needs an identity provider's provisioning token.</summary>
    public static TBuilder RequireProvisioningToken<TBuilder>(this TBuilder builder, string reason)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return builder.RequireAuthorization(ProvisioningEndpoint.Policy).WithMetadata(new ProvisioningEndpoint(reason));
    }

    /// <summary>The route needs a permission on a resource of the given kind (the workspace by default).</summary>
    public static TBuilder RequirePermission<TBuilder>(this TBuilder builder, Permission permission, string? scope = null, string resourceKind = ResourceRef.WorkspaceKind)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceKind);
        return builder.RequireAuthorization().WithMetadata(new PermissionEndpoint(permission, scope, resourceKind)).AddEndpointFilter<TBuilder, PermissionEndpointFilter>();
    }

    /// <summary>Registers the filter and the workspace's resolver; modules add the resolvers of their resources.</summary>
    public static IServiceCollection AddPrismRagEndpointSecurity(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(PermissionEndpointFilter)))
        {
            return services;
        }

        services.AddSingleton<PermissionEndpointFilter>();
        services.AddSingleton<AuditEndpointFilter>();
        services.AddSingleton<IResourceRefResolver, WorkspaceResourceResolver>();
        services.AddAuthorizationBuilder()
            .AddPolicy(PlatformAdminEndpoint.Policy, policy => policy.RequireAuthenticatedUser().RequireClaim(PrismRagClaimTypes.PlatformAdmin, "true"))
            .AddPolicy(ProvisioningEndpoint.Policy, policy => policy.RequireAuthenticatedUser().RequireClaim(PrismRagClaimTypes.Credential, CredentialKinds.ScimToken));
        return services;
    }
}

/// <summary>A route of the API with what it requires, for the tests and the documentation.</summary>
/// <param name="Pattern">The route's pattern.</param>
/// <param name="Methods">Its HTTP methods.</param>
/// <param name="Security">What it requires; null when it declares nothing, which the rule refuses.</param>
public sealed record EndpointSecurityMetadata(string Pattern, IReadOnlyList<string> Methods, EndpointSecurity? Security)
{
    /// <summary>The prefixes of the product's APIs: every route under them declares what it requires.</summary>
    public static IReadOnlyList<string> ApiPrefixes { get; } = ["/api/", "/openai/", "/mcp"];

    /// <summary>Every route of the API's prefixes, with what it declares.</summary>
    public static IReadOnlyList<EndpointSecurityMetadata> Describe(IEnumerable<EndpointDataSource> sources)
    {
        ArgumentNullException.ThrowIfNull(sources);
        return
        [
            .. sources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
                .Select(endpoint => (Endpoint: endpoint, Pattern: "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/')))
                .Where(route => ApiPrefixes.Any(prefix => route.Pattern.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
                .Select(route => new EndpointSecurityMetadata(
                    route.Pattern,
                    route.Endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? [],
                    route.Endpoint.Metadata.GetMetadata<EndpointSecurity>()))
                .OrderBy(route => route.Pattern, StringComparer.Ordinal),
        ];
    }

    /// <summary>The routes that declare nothing: each one fails the rule.</summary>
    public static IReadOnlyList<string> Undeclared(IEnumerable<EndpointDataSource> sources) =>
        [.. Describe(sources).Where(route => route.Security is null).Select(route => $"{string.Join(",", route.Methods)} {route.Pattern} declares no security: add AllowAnonymousBecause, RequireSignedIn or RequirePermission.")];
}
