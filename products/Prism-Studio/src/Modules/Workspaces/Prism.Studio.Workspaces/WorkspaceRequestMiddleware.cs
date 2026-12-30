using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel;
using Prism.Studio.Telemetry;

namespace Prism.Studio.Workspaces;

/// <summary>The workspace of a request (L08, section 2): the path <c>/api/v1/workspaces/{workspace}/…</c> names it, never a header. A development
/// key (T3.5, until T4.7) names its caller, whose workspace must be the path's. Otherwise, in single mode the principal is the implicit owner of
/// the one workspace; in multi mode it is the person signed in, a member of the workspace (T4.2), whose session also carries the forgery token on a change. The scope is open for
/// the rest of the request. The OpenAI form's routes, under <c>/openai/v1</c>, take the workspace from their key (T9.5).</summary>
public sealed class WorkspaceRequestMiddleware(RequestDelegate next, StudioTenancyOptions tenancy, DevelopmentKeys keys, ILogger<WorkspaceRequestMiddleware> logger)
{
    /// <summary>The prefix of the routes that belong to a workspace.</summary>
    public const string Prefix = "/api/v1/workspaces/";

    /// <summary>Handles a request.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var path = context.Request.Path.Value ?? string.Empty;
        if (path.StartsWith(OpenAiErrors.BasePath + "/", StringComparison.Ordinal))
        {
            await OpenAiAsync(context);
            return;
        }

        if (!path.StartsWith(Prefix, StringComparison.Ordinal))
        {
            await next(context);
            return;
        }

        var slug = path[Prefix.Length..].Split('/', 2)[0];
        if (!WorkspaceId.TryParse(slug, out var workspace))
        {
            await RefuseAsync(context, StudioErrors.Create(StudioErrors.NotFound, "There is no such workspace."));
            return;
        }

        if (tenancy.Mode == TenancyMode.Single && workspace != tenancy.SingleWorkspace)
        {
            await RefuseAsync(context, StudioErrors.Create(StudioErrors.NotFound, "There is no such workspace."));
            return;
        }

        // The request's span and every log line written while it is served carry the workspace (L11, section 5): the scope is the logger
        // factory's, shared by every logger.
        Activity.Current?.SetTag(StudioTelemetry.TenantAttribute, workspace.Value);
        using var logScope = logger.BeginScope(StudioTelemetry.LogScope(workspace.Value));

        if (BearerOf(context.Request) is { } bearer)
        {
            // An API key (T4.7): found by its prefix in the workspace the path names, so that one of another workspace is not valid here. An embed
            // token opens its app's public routes and no route of a workspace (T9.2), and is answered as any credential that is not valid here.
            if (Infrastructure.Security.CredentialFormat.Parse(bearer) is { } parsed && context.RequestServices.GetService(typeof(Credentials.CredentialStore)) is Credentials.CredentialStore store)
            {
                if (parsed.Kind == Infrastructure.Security.CredentialFormat.EmbedToken)
                {
                    await RefuseAsync(context, StudioErrors.Create(StudioErrors.AuthRequired, "The credential is not valid."));
                    return;
                }

                var resolved = await store.ResolveAsync(workspace, bearer, context.Request.Headers.Origin.ToString() is { Length: > 0 } origin ? origin : null, context.RequestAborted);
                if (resolved.IsFailure)
                {
                    await RefuseAsync(context, resolved.Error!);
                    return;
                }

                // A key holds no role (L08, section 2, step 3): only an active workspace serves it, where a suspended one still lets an
                // administrator read. The answer is the one a member's session gets.
                if (ClosedToKeys(resolved.Value.WorkspaceState) is { } closedToKey)
                {
                    await RefuseAsync(context, closedToKey);
                    return;
                }

                // A key's requests are limited across the instances (L08, section 6; T4.8).
                if (resolved.Value.Principal.Subject.StartsWith("key:", StringComparison.Ordinal)
                    && context.RequestServices.GetService(typeof(Infrastructure.Limits.IRateLimiter)) is Infrastructure.Limits.IRateLimiter limiter)
                {
                    var decision = await limiter.TryAcquireAsync(Infrastructure.Limits.RateLimit.Key, resolved.Value.Principal.Subject[4..], context.RequestAborted);
                    if (!decision.Admitted)
                    {
                        await RefuseAsync(context, decision.ToError("with this key"));
                        return;
                    }
                }

                // The key's scope goes with the request (L08, section 1.2): the gate of the workspace's routes (KeyRouteGate) lets it reach
                // only the routes open to keys whose permission its scope holds.
                using (WorkspaceContext.Begin(resolved.Value.Principal, role: null, resolved.Value.Apps, resolved.Value.EffectivePermissions))
                {
                    await next(context);
                }

                return;
            }

            if (keys.Find(bearer) is not { } caller)
            {
                await RefuseAsync(context, StudioErrors.Create(StudioErrors.AuthRequired, "The credential is not valid."));
                return;
            }

            // A key of another workspace learns nothing of this one.
            if (caller.Workspace != workspace)
            {
                await RefuseAsync(context, StudioErrors.Create(StudioErrors.NotFound, "There is no such workspace."));
                return;
            }

            using (WorkspaceContext.Begin(caller.Principal, caller.Role, caller.Apps))
            {
                await next(context);
            }

            return;
        }

        if (tenancy.Mode == TenancyMode.Single)
        {
            using (WorkspaceContext.Begin(new Principal(workspace, StudioTenancyOptions.ImplicitOwner, PrincipalKind.User), WorkspaceRole.Owner))
            {
                await next(context);
            }

            return;
        }

        // A person signed in (T4.2): a member of the workspace, directly or through a directory group, in a state that admits the request.
        if (SessionUserOf(context) is not { } person || context.RequestServices.GetService(typeof(Members.MembershipReader)) is not Members.MembershipReader memberships)
        {
            await RefuseAsync(context, StudioErrors.Create(StudioErrors.AuthRequired, "Sign in to use a workspace."));
            return;
        }

        if (await ProtectAsync(context) is { } refused)
        {
            await RefuseAsync(context, refused);
            return;
        }

        if (await memberships.OfAsync(person, workspace, context.RequestAborted) is not { } membership)
        {
            await RefuseAsync(context, StudioErrors.Create(StudioErrors.NotFound, "There is no such workspace."));
            return;
        }

        if (Admits(membership, context.Request.Method, path[(Prefix.Length + slug.Length)..].TrimStart('/')) is { } closed)
        {
            await RefuseAsync(context, closed);
            return;
        }

        // The policy in force may let a person in only with a second factor (the deployment's rule, or the workspace's own): a session opened
        // without one is refused on every route of the workspace, and the routes of the account, where one is set up, are not the
        // workspace's. The policy is read only for such a session. A key and an embed token are not people and never come here.
        if (!HasSecondFactor(context.User)
            && context.RequestServices.GetService(typeof(Policy.PostgreSqlPolicyStore)) is Policy.PostgreSqlPolicyStore policies
            && (await policies.GetEffectiveAsync(workspace, context.RequestAborted)).RequireSecondFactor)
        {
            await RefuseAsync(context, SecondFactorRequired());
            return;
        }

        // The person's role gives the permissions in each component (PermissionMap); their directory groups go with them.
        var groups = await memberships.GroupsOfAsync(person, workspace, context.RequestAborted);
        using (WorkspaceContext.Begin(Members.SessionPrincipals.For(workspace, person) with { Groups = groups }, membership.Role))
        {
            await next(context);
        }
    }

    /// <summary>The OpenAI form (T9.5; L07, section 9): <c>/openai/v1/…</c> with a key and no workspace in the address. An API key names its
    /// workspace by its lookup prefix, and is then resolved there as on every route; a development key names its own. An embed token, a session
    /// and no credential are refused. Every refusal is in OpenAI's error object.</summary>
    private async Task OpenAiAsync(HttpContext context)
    {
        var refused = StudioErrors.Create(StudioErrors.AuthRequired, "Give an API key of the workspace as the bearer token.");
        if (BearerOf(context.Request) is not { } bearer)
        {
            await OpenAiErrors.WriteAsync(context, refused);
            return;
        }

        if (Infrastructure.Security.CredentialFormat.Parse(bearer) is { } parsed)
        {
            if (parsed.Kind != Infrastructure.Security.CredentialFormat.ApiKey
                || context.RequestServices.GetService(typeof(Credentials.CredentialStore)) is not Credentials.CredentialStore store
                || await store.WorkspaceOfKeyAsync(bearer, context.RequestAborted) is not { } workspace
                || (tenancy.Mode == TenancyMode.Single && workspace != tenancy.SingleWorkspace))
            {
                await OpenAiErrors.WriteAsync(context, refused);
                return;
            }

            var resolved = await store.ResolveAsync(workspace, bearer, null, context.RequestAborted);
            if (resolved.IsFailure)
            {
                await OpenAiErrors.WriteAsync(context, resolved.Error!);
                return;
            }

            if (ClosedToKeys(resolved.Value.WorkspaceState) is { } closedToKey)
            {
                await OpenAiErrors.WriteAsync(context, closedToKey);
                return;
            }

            Activity.Current?.SetTag(StudioTelemetry.TenantAttribute, workspace.Value);
            using var logScope = logger.BeginScope(StudioTelemetry.LogScope(workspace.Value));
            if (context.RequestServices.GetService(typeof(Infrastructure.Limits.IRateLimiter)) is Infrastructure.Limits.IRateLimiter limiter)
            {
                var decision = await limiter.TryAcquireAsync(Infrastructure.Limits.RateLimit.Key, resolved.Value.Principal.Subject[4..], context.RequestAborted);
                if (!decision.Admitted)
                {
                    await OpenAiErrors.WriteAsync(context, decision.ToError("with this key"));
                    return;
                }
            }

            // The OpenAI form uses apps: a key whose scope does not hold that is refused here, since these routes are no workspace's group.
            var scope = resolved.Value.EffectivePermissions;
            if (!scope.Contains(Permission.UseApps))
            {
                await OpenAiErrors.WriteAsync(context, Credentials.KeyRoutes.Refused([Permission.UseApps]));
                return;
            }

            using (WorkspaceContext.Begin(resolved.Value.Principal, role: null, resolved.Value.Apps, scope))
            {
                await next(context);
            }

            return;
        }

        if (keys.Find(bearer) is not { } caller || (tenancy.Mode == TenancyMode.Single && caller.Workspace != tenancy.SingleWorkspace))
        {
            await OpenAiErrors.WriteAsync(context, refused);
            return;
        }

        Activity.Current?.SetTag(StudioTelemetry.TenantAttribute, caller.Workspace.Value);
        using (logger.BeginScope(StudioTelemetry.LogScope(caller.Workspace.Value)))
        using (WorkspaceContext.Begin(caller.Principal, caller.Role, caller.Apps))
        {
            await next(context);
        }
    }

    /// <summary>The person a session names; null for no session, or for another credential (a provisioning token reaches no workspace).</summary>
    public static Guid? SessionUserOf(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var user = context.User;
        return user.Identity?.IsAuthenticated == true && user.HasClaim(IdentityClaimTypes.Credential, CredentialKinds.Session)
            && Kernel.Ids.UserId.TryParse(user.FindFirst(IdentityClaimTypes.UserId)?.Value, out var person) ? person.Value : null;
    }

    /// <summary>Whether a workspace's state admits a request (L08, section 2, step 3): an active one every request; a provisioning one the
    /// reading of itself and of its provisioning, and asking it to try again; a suspended one reads by an administrator or the owner; one being
    /// deleted the reading of its provisioning.</summary>
    public static Error? Admits(Members.Membership membership, string method, string rest)
    {
        ArgumentNullException.ThrowIfNull(membership);
        var reads = HttpMethods.IsGet(method) || HttpMethods.IsHead(method);
        var provisioning = rest.StartsWith("provisioning", StringComparison.Ordinal);
        var admitted = membership.State switch
        {
            "active" => true,
            "provisioning" => (reads && rest.Length == 0) || provisioning,
            "suspended" => reads && membership.Role.IsAtLeast(WorkspaceRole.Admin),
            "deleting" => reads && provisioning,
            _ => false,
        };
        return admitted ? null : StudioErrors.Create(StudioErrors.WorkspaceNotActive, $"The workspace is {membership.State}.");
    }

    /// <summary>Whether a session was opened with a second factor (the claim <c>amr</c> holds <c>mfa</c>): the person gave an authenticator
    /// app's code, a passkey or a recovery code when they signed in, or set a second factor up in this session. A person who has none signs in
    /// without one, and a person who has one cannot sign in without giving it, so the session says both.</summary>
    public static bool HasSecondFactor(System.Security.Claims.ClaimsPrincipal user)
    {
        ArgumentNullException.ThrowIfNull(user);
        return user.HasClaim(IdentityClaimTypes.AuthenticationMethod, AuthenticationMethods.MultiFactor);
    }

    /// <summary>The refusal of a session without a second factor where the policy in force asks one
    /// (<c>studio.workspace.second_factor_required</c>): the client sends the person to set one up in their account.</summary>
    public static Error SecondFactorRequired() => StudioErrors.Create(StudioErrors.WorkspaceSecondFactorRequired,
        "The workspace's policy asks for a second factor: set one up in your account, or sign in again with the one you have.");

    /// <summary>Whether a workspace's state closes it to a key, which holds no role: every state but <c>active</c> does, with the error a
    /// member's session is answered (<see cref="Admits"/>). An embed token of such a workspace is not found at all, on its public routes.</summary>
    public static Error? ClosedToKeys(string state) =>
        state == Credentials.CredentialStore.Active ? null : StudioErrors.Create(StudioErrors.WorkspaceNotActive, $"The workspace is {state}.");

    // A session rides on cookies: a state-changing request needs HTTPS outside development and the forgery token (design 07, section 2).
    private static async Task<Error?> ProtectAsync(HttpContext context)
    {
        var method = context.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method))
        {
            return null;
        }

        if (!context.Request.IsHttps && !RequestProtection.AllowsPlainHttp(context.RequestServices.GetRequiredService<IConfiguration>(), context.RequestServices.GetRequiredService<IHostEnvironment>()))
        {
            return new Error(RequestProtectionCodes.HttpsRequired, "Use HTTPS: credentials are not accepted over plain HTTP.", ErrorKind.Validation);
        }

        if (context.RequestServices.GetService<IAntiforgery>() is { } antiforgery)
        {
            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                return new Error(RequestProtectionCodes.AntiforgeryFailed, $"Send the forgery token of the readable cookie prism-studio-csrf in the {RequestProtection.AntiforgeryHeader} header.", ErrorKind.Validation);
            }
        }

        return null;
    }

    private static string? BearerOf(HttpRequest request) =>
        request.Headers.Authorization.ToString() is { Length: > 7 } value && value.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? value[7..].Trim() : null;

    /// <summary>Writes an error as problem details (L09, section 6).</summary>
    public static async Task RefuseAsync(HttpContext context, Error error)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(error);
        context.Response.StatusCode = StudioErrors.StatusOf(error.Kind);
        if (error.Details.TryGetValue("retryAfter", out var retryAfter))
        {
            context.Response.Headers.RetryAfter = retryAfter;
        }

        context.Response.ContentType = "application/problem+json";
        await JsonSerializer.SerializeAsync(context.Response.Body, new
        {
            type = $"https://prism.example/errors/{error.Code}",
            title = error.Kind == ErrorKind.NotFound ? "The resource was not found." : error.Kind == ErrorKind.Unauthenticated ? "Authentication is required." : error.Message,
            status = context.Response.StatusCode,
            code = error.Code,
            detail = error.Message,
            retryable = error.Retryable,
            traceId = System.Diagnostics.Activity.Current?.TraceId.ToString(),
        }, cancellationToken: context.RequestAborted);
    }
}
