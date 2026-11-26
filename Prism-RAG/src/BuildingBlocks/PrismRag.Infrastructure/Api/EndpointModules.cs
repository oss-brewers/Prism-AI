using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Identity.Contracts;
using PrismRag.Platform.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Api;

/// <summary>
/// The endpoints of one module. A module registers its own with <see cref="EndpointModuleExtensions.AddEndpointModule{TModule}"/>,
/// and the API host maps every registered module with <see cref="EndpointModuleExtensions.MapPrismRagEndpoints"/>.
/// </summary>
public interface IEndpointModule
{
    /// <summary>Maps the module's routes.</summary>
    void MapEndpoints(IEndpointRouteBuilder endpoints);
}

/// <summary>Registers and maps the modules' endpoints.</summary>
public static class EndpointModuleExtensions
{
    /// <summary>Registers a module's endpoints, once.</summary>
    public static IServiceCollection AddEndpointModule<TModule>(this IServiceCollection services)
        where TModule : class, IEndpointModule
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IEndpointModule, TModule>());
        return services;
    }

    /// <summary>Maps the routes of every registered module, in the order they were registered.</summary>
    public static IEndpointRouteBuilder MapPrismRagEndpoints(this IEndpointRouteBuilder endpoints)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        foreach (var module in endpoints.ServiceProvider.GetServices<IEndpointModule>())
        {
            module.MapEndpoints(endpoints);
        }

        return endpoints;
    }

    /// <summary>
    /// The group of a module's routes under <c>/api/v1</c>, with the module's tag: the convention every module
    /// follows (FR-API-001).
    /// </summary>
    public static RouteGroupBuilder MapApiGroup(this IEndpointRouteBuilder endpoints, string prefix, string tag)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        return endpoints.MapGroup("/api/v1/" + prefix.TrimStart('/')).WithTags(tag);
    }
}

/// <summary>The route needs a platform administrator (FR-ADM-008), for the reason given.</summary>
/// <param name="Reason">What the administrator does there.</param>
public sealed record PlatformAdminEndpoint(string Reason) : EndpointSecurity
{
    /// <summary>The authorization policy of the routes.</summary>
    public const string Policy = "PrismRag.PlatformAdmin";
}

/// <summary>The route's calls are written to the audit log (FR-ID-040), under the action given.</summary>
/// <param name="Action">The action, such as <c>auth.sign_in</c>.</param>
/// <param name="TargetKind">The kind of thing the route acts on, if any.</param>
/// <param name="TargetRouteValue">The route value that names it, if any.</param>
public sealed record AuditedEndpoint(string Action, string? TargetKind, string? TargetRouteValue);

/// <summary>
/// Writes an audit record for every call of a route marked <see cref="AuditedEndpoint"/>, once the handler has
/// answered: the actor, the workspace, the action, the target, the outcome by the answer's status, and the client's
/// address. A host without the audit log writes nothing.
/// </summary>
public sealed class AuditEndpointFilter : IEndpointFilter
{
    /// <inheritdoc />
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext context, EndpointFilterDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var answer = await next(context).ConfigureAwait(false);
        var http = context.HttpContext;
        if (http.GetEndpoint()?.Metadata.GetMetadata<AuditedEndpoint>() is not { } audited || http.RequestServices.GetService<IAuditLog>() is not { } log)
        {
            return answer;
        }

        var status = answer is IStatusCodeHttpResult { StatusCode: { } code } ? code : http.Response.StatusCode;
        // The workspace the route names, which the action concerns; else the one the request acts in.
        var workspace = http.Request.RouteValues.TryGetValue(WorkspaceResourceResolver.RouteValue, out var named) && WorkspaceId.TryParse(named?.ToString(), out var routed)
            ? routed
            : http.RequestServices.GetService<IWorkspaceContext>()?.Current;
        var target = audited.TargetRouteValue is { } value && http.Request.RouteValues.TryGetValue(value, out var id) ? id?.ToString() : null;
        await log.AppendAsync(
            new AuditRecord(
                audited.Action,
                status < 400 ? AuditRecord.Success : AuditRecord.Failure,
                workspace,
                UserId.TryParse(http.User.FindFirstValue(PrismRagClaimTypes.UserId), out var actor) ? actor : null,
                audited.TargetKind,
                target,
                http.Connection.RemoteIpAddress?.ToString(),
                new Dictionary<string, string>(StringComparer.Ordinal) { ["status"] = status.ToString(System.Globalization.CultureInfo.InvariantCulture) }),
            CancellationToken.None).ConfigureAwait(false);
        return answer;
    }
}

/// <summary>Declares a platform-administration route, and an audited one.</summary>
public static class PlatformEndpointExtensions
{
    /// <summary>The route needs a platform administrator.</summary>
    public static TBuilder RequirePlatformAdmin<TBuilder>(this TBuilder builder, string reason)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return builder.RequireAuthorization(PlatformAdminEndpoint.Policy).WithMetadata(new PlatformAdminEndpoint(reason));
    }

    /// <summary>The route's calls go to the audit log under the action given.</summary>
    public static TBuilder Audited<TBuilder>(this TBuilder builder, string action, string? targetKind = null, string? targetRouteValue = null)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        return builder.WithMetadata(new AuditedEndpoint(action, targetKind, targetRouteValue)).AddEndpointFilter<TBuilder, AuditEndpointFilter>();
    }
}
