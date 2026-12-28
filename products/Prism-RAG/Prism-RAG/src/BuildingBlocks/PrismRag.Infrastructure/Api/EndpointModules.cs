using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Access;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
    /// The root of every route of the context layer (C6.6; the suite's API surface, AR-1): <c>/rag/v1</c>, so that the
    /// routes do not collide with another component's in one host. The reference host also answers <c>/api/v1</c>, the
    /// root of the releases before, as an alias.
    /// </summary>
    public const string ApiRoot = "/rag/v1";

    /// <summary>The root of the releases before C6.6, which the reference host answers as an alias of <see cref="ApiRoot"/>.</summary>
    public const string LegacyApiRoot = "/api/v1";

    /// <summary>
    /// The group of a module's routes under <see cref="ApiRoot"/>, with the module's tag: the convention every module
    /// follows (FR-API-001).
    /// </summary>
    public static RouteGroupBuilder MapApiGroup(this IEndpointRouteBuilder endpoints, string prefix, string tag)
    {
        ArgumentNullException.ThrowIfNull(endpoints);
        ArgumentException.ThrowIfNullOrWhiteSpace(prefix);
        return endpoints.MapGroup(ApiRoot + "/" + prefix.TrimStart('/')).WithTags(tag);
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
/// What a handler adds to the audit record of its call: the target it made or found when no route value names it, the
/// actor it signed in, and a failure its answer's status does not show, such as a sign-in through another site that
/// ends in a redirect either way.
/// </summary>
public static class AuditContext
{
    private const string TargetKey = "PrismRag.Audit.Target";
    private const string FailureKey = "PrismRag.Audit.Failure";
    private const string ActorKey = "PrismRag.Audit.Actor";

    /// <summary>The id of the target of the call, for a route whose target no route value names.</summary>
    public static void SetAuditTarget(this HttpContext context, string target)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        context.Items[TargetKey] = target;
    }

    /// <summary>The subject the call acted for, when the request carried no credential of theirs, such as a sign-in.</summary>
    public static void SetAuditActor(this HttpContext context, string actor)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        context.Items[ActorKey] = actor;
    }

    /// <summary>The call failed, for the reason given (a stable code, never a secret), whatever its answer's status.</summary>
    public static void SetAuditFailure(this HttpContext context, string reason)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        context.Items[FailureKey] = reason;
    }

    internal static string? TargetOf(HttpContext context) => context.Items.TryGetValue(TargetKey, out var value) ? value as string : null;

    internal static string? FailureOf(HttpContext context) => context.Items.TryGetValue(FailureKey, out var value) ? value as string : null;

    internal static string? ActorOf(HttpContext context) => context.Items.TryGetValue(ActorKey, out var value) ? value as string : null;
}

/// <summary>
/// The sharing change a request asks for (FR-ID-020): the request body of an update that has a string member
/// <c>SharingScope</c>, set. A call that changes a sharing scope is audited as <c>&lt;kind&gt;.sharing_change</c> of the
/// route's target kind rather than as the route's own action, whichever module's route carries it.
/// </summary>
public static class SharingChange
{
    /// <summary>The sharing scope one of the arguments asks for, or null when none asks for a change.</summary>
    public static string? Of(IEnumerable<object?> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        foreach (var argument in arguments)
        {
            if (argument is null or string || argument.GetType().IsPrimitive)
            {
                continue;
            }

            if (argument.GetType().GetProperty("SharingScope")?.GetValue(argument) is string { Length: > 0 } scope)
            {
                return scope;
            }
        }

        return null;
    }
}

/// <summary>
/// Writes an audit record for every call of a route marked <see cref="AuditedEndpoint"/>, once the handler has
/// answered: the actor, the workspace, the action, the target, the outcome by the answer's status, and the client's
/// address. A handler may name the target, the actor and a failure through <see cref="AuditContext"/>; a request that
/// changes a sharing scope is recorded as a sharing change. A host without the audit log writes nothing.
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
        if (http.GetEndpoint()?.Metadata.GetMetadata<AuditedEndpoint>() is not { } audited || http.RequestServices.GetService<IAuditRecorder>() is not { } log)
        {
            return answer;
        }

        var status = answer is IStatusCodeHttpResult { StatusCode: { } code } ? code : http.Response.StatusCode;
        // The workspace the route names, which the action concerns; else the one the request acts in.
        var workspace = http.Request.RouteValues.TryGetValue(WorkspaceResourceResolver.RouteValue, out var named) && TenantId.TryParse(named?.ToString(), out var routed)
            ? routed
            : http.RequestServices.GetService<IKnowledgeContext>()?.Current;
        var target = AuditContext.TargetOf(http)
            ?? (audited.TargetRouteValue is { } value && http.Request.RouteValues.TryGetValue(value, out var id) ? id?.ToString() : null);
        var failure = AuditContext.FailureOf(http);
        var details = new Dictionary<string, string>(StringComparer.Ordinal) { ["status"] = status.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        if (failure is not null)
        {
            details["reason"] = failure;
        }

        // A change of sharing is a security-relevant action of its own (FR-ID-040), whichever route carries it.
        var sharing = SharingChange.Of(context.Arguments);
        var action = sharing is not null && audited.TargetKind is { } kind ? $"{kind}.sharing_change" : audited.Action;
        if (sharing is not null)
        {
            details["sharingScope"] = sharing;
        }

        var actor = AuditContext.ActorOf(http) ?? http.User.FindFirstValue(PrismRagClaimTypes.Subject);
        var actorKind = actor is null ? "system" : http.User.FindFirstValue(PrismRagClaimTypes.PrincipalKind) ?? "user";
        var clock = http.RequestServices.GetService<TimeProvider>() ?? TimeProvider.System;
        await log.RecordAsync(
            new KnowledgeAuditRecord(
                workspace,
                actorKind,
                actor,
                action,
                audited.TargetKind,
                target,
                status < 400 && failure is null ? KnowledgeAuditRecord.Success : KnowledgeAuditRecord.Failure,
                clock.GetUtcNow())
            {
                SourceAddress = http.Connection.RemoteIpAddress?.ToString(),
                TraceId = System.Diagnostics.Activity.Current?.TraceId.ToString(),
                Details = details,
            },
            CancellationToken.None).ConfigureAwait(false);
        return answer;
    }
}

/// <summary>
/// Writes an audit record from work that answers no request, such as a job, for a module the audit log's own module
/// depends on and which therefore cannot use its contracts (modules have no cycles). A host without the audit log
/// writes nothing.
/// </summary>
public static class AuditTrail
{
    /// <summary>Appends a successful action to the audit log of a host that has one.</summary>
    public static async Task AppendSuccessAsync(
        IServiceProvider services,
        string action,
        TenantId? workspace,
        string? actor,
        string targetKind,
        string targetId,
        IReadOnlyDictionary<string, string>? details,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        if (services.GetService<IAuditRecorder>() is { } log)
        {
            var clock = services.GetService<TimeProvider>() ?? TimeProvider.System;
            await log.RecordAsync(
                new KnowledgeAuditRecord(workspace, actor is null ? "system" : "user", actor, action, targetKind, targetId, KnowledgeAuditRecord.Success, clock.GetUtcNow())
                {
                    Details = details ?? new Dictionary<string, string>(StringComparer.Ordinal),
                },
                cancellationToken).ConfigureAwait(false);
        }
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
