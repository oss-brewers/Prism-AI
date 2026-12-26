using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Kernel.Ids;
using Prism.Studio.Planes;

namespace Prism.Studio.Identity.Endpoints;

using Error = Prism.Studio.Kernel.Error;

/// <summary>What the Identity module's routes require, and the records they write: Studio's counterpart of the endpoint security the module
/// used in Prism-RAG. A route outside a workspace either lets anyone in (sign-in), requires a signed-in person, the deployment's operator, or
/// an identity provider's provisioning token. A route that changes state records its action in the deployment's audit trail, in the system
/// chain, since a person's account belongs to no workspace (L08, section 7).</summary>
internal static class IdentityEndpointSecurity
{
    /// <summary>The actions of L08, section 7, for the module's own names; a name without one is recorded as <c>studio.identity.</c> and itself.</summary>
    private static readonly Dictionary<string, string> Actions = new(StringComparer.Ordinal)
    {
        ["auth.sign_in"] = "studio.signin",
        ["auth.second_factor"] = "studio.signin",
        ["auth.external_sign_in"] = "studio.signin",
        ["auth.sign_out"] = "studio.signout",
        ["mfa.totp_enable"] = "studio.mfa.added",
        ["mfa.passkey_register"] = "studio.mfa.added",
        ["mfa.totp_disable"] = "studio.mfa.removed",
        ["mfa.passkey_remove"] = "studio.mfa.removed",
    };

    /// <summary>A route that acts outside every workspace; a marker, as Studio's workspace middleware only takes <c>/api/v1/workspaces/…</c>.</summary>
    public static TBuilder ActsOutsideWorkspaces<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder => builder;

    /// <summary>A route anyone may call, and why.</summary>
    public static TBuilder AllowAnonymousBecause<TBuilder>(this TBuilder builder, string reason)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return builder;
    }

    /// <summary>A route for a signed-in person: anyone else is answered <c>studio.auth.required</c>.</summary>
    public static TBuilder RequireSignedIn<TBuilder>(this TBuilder builder, string reason)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        builder.AddEndpointFilter(static async (invocation, next) =>
            SignedIn(invocation.HttpContext.User) ? await next(invocation) : StudioErrors.Create(StudioErrors.AuthRequired, "Sign in first.").ToProblem());
        return builder;
    }

    /// <summary>A route for the deployment's operator (L08, section 2).</summary>
    public static TBuilder RequirePlatformAdmin<TBuilder>(this TBuilder builder, string reason)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        builder.AddEndpointFilter(static async (invocation, next) =>
        {
            var user = invocation.HttpContext.User;
            if (!SignedIn(user))
            {
                return StudioErrors.Create(StudioErrors.AuthRequired, "Sign in first.").ToProblem();
            }

            return user.HasClaim(IdentityClaimTypes.Operator, "true") ? await next(invocation) : StudioErrors.Create(StudioErrors.AuthForbidden, "Only the deployment's operator may do this.").ToProblem();
        });
        return builder;
    }

    /// <summary>A route for an identity provider with a provisioning token (SCIM).</summary>
    public static TBuilder RequireProvisioningToken<TBuilder>(this TBuilder builder, string reason)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        builder.AddEndpointFilter(static async (invocation, next) =>
            invocation.HttpContext.User.FindFirstValue(IdentityClaimTypes.Credential) == CredentialKinds.ScimToken
                ? await next(invocation)
                : Results.Json(new { schemas = ScimErrorSchemas, status = "401", detail = "A provisioning token is required." },
                    statusCode: StatusCodes.Status401Unauthorized, contentType: "application/scim+json"));
        return builder;
    }

    /// <summary>Records the route's action when it ends: the action of L08 for the module's name, the target by kind and, where the route names
    /// it, by its route value, else the user. A refused sign-in is <c>studio.signin.failed</c>; another refusal records nothing.</summary>
    public static TBuilder Audited<TBuilder>(this TBuilder builder, string action, string? targetKind = null, string? targetRouteValue = null)
        where TBuilder : IEndpointConventionBuilder
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(action);
        builder.AddEndpointFilter(async (invocation, next) =>
        {
            var result = await next(invocation);
            var context = invocation.HttpContext;
            var status = result is IStatusCodeHttpResult { StatusCode: { } code } ? code : context.Response.StatusCode;
            var studio = Actions.GetValueOrDefault(action) ?? ("studio.identity." + action);
            var failure = AuditContext.FailureOf(context);
            var succeeded = status < 400 && failure is null;
            if (!succeeded && studio != "studio.signin")
            {
                return result;
            }

            if (context.RequestServices.GetService<IStudioAuditor>() is { } auditor)
            {
                var user = AuditContext.ActorOf(context)?.ToString() ?? context.User.FindFirstValue(IdentityClaimTypes.UserId);
                var target = targetRouteValue is not null && context.Request.RouteValues.TryGetValue(targetRouteValue, out var value) ? value?.ToString()
                    : AuditContext.TargetOf(context) ?? user;
                var details = new Dictionary<string, string> { ["address"] = context.Connection.RemoteIpAddress?.ToString() ?? "unknown" };
                if (failure is not null)
                {
                    details["reason"] = failure;
                }

                var entry = new AuditEntry(user is null ? AuditActors.System : AuditActors.User, user ?? "anonymous", succeeded ? studio : "studio.signin.failed",
                    targetKind ?? "user", target ?? "unknown", succeeded ? "ok" : "refused", TimeProvider.System.GetUtcNow())
                {
                    TraceId = System.Diagnostics.Activity.Current?.TraceId.ToString(),
                    Details = details,
                };
                await auditor.RecordAsync(workspace: null, entry, context.RequestAborted);
            }

            return result;
        });
        return builder;
    }

    private static readonly string[] ScimErrorSchemas = ["urn:ietf:params:scim:api:messages:2.0:Error"];

    private static bool SignedIn(ClaimsPrincipal user) =>
        user.Identity?.IsAuthenticated == true && user.FindFirstValue(IdentityClaimTypes.Credential) is null or CredentialKinds.Session;
}

/// <summary>What a handler adds to the audit record of its call (received from Prism-RAG's endpoint modules): the target it made or found when
/// no route value names it, the actor it signed in, and a failure its answer's status does not show.</summary>
internal static class AuditContext
{
    private const string TargetKey = "Prism.Studio.Audit.Target";
    private const string FailureKey = "Prism.Studio.Audit.Failure";
    private const string ActorKey = "Prism.Studio.Audit.Actor";

    /// <summary>The id of the call's target, for a route whose target no route value names.</summary>
    public static void SetAuditTarget(this HttpContext context, string target)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        context.Items[TargetKey] = target;
    }

    /// <summary>The user the call acted for, when the request carried no credential of theirs, such as a sign-in.</summary>
    public static void SetAuditActor(this HttpContext context, UserId actor)
    {
        ArgumentNullException.ThrowIfNull(context);
        context.Items[ActorKey] = actor;
    }

    /// <summary>The call failed, for the reason given (a stable code, never a secret), whatever its answer's status.</summary>
    public static void SetAuditFailure(this HttpContext context, string reason)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        context.Items[FailureKey] = reason;
    }

    public static string? TargetOf(HttpContext context) => context.Items.TryGetValue(TargetKey, out var value) ? value as string : null;

    public static string? FailureOf(HttpContext context) => context.Items.TryGetValue(FailureKey, out var value) ? value as string : null;

    public static UserId? ActorOf(HttpContext context) => context.Items.TryGetValue(ActorKey, out var value) && value is UserId actor ? actor : null;
}
