using System.Diagnostics;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Prism.Studio.Kernel;
using Prism.Studio.Telemetry;

namespace Prism.Studio.Workspaces;

/// <summary>The workspace of a request (L08, section 2): the path <c>/api/v1/workspaces/{workspace}/…</c> names it, never a header. A development
/// key (T3.5, until T4.7) names its caller, whose workspace must be the path's. Otherwise, in single mode the principal is the implicit owner of
/// the one workspace; in multi mode it comes from sign-in (T4.1), and until then a request is refused as unauthenticated. The scope is open for
/// the rest of the request.</summary>
public sealed class WorkspaceRequestMiddleware(RequestDelegate next, StudioTenancyOptions tenancy, DevelopmentKeys keys, ILogger<WorkspaceRequestMiddleware> logger)
{
    /// <summary>The prefix of the routes that belong to a workspace.</summary>
    public const string Prefix = "/api/v1/workspaces/";

    /// <summary>Handles a request.</summary>
    public async Task InvokeAsync(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var path = context.Request.Path.Value ?? string.Empty;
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
            // An API key or an embed token (T4.7): found by its prefix in the workspace the path names, so that one of another workspace is not
            // valid here, and an embed token only from a page of its origins.
            if (Infrastructure.Security.CredentialFormat.Parse(bearer) is not null && context.RequestServices.GetService(typeof(Credentials.CredentialStore)) is Credentials.CredentialStore store)
            {
                var resolved = await store.ResolveAsync(workspace, bearer, context.Request.Headers.Origin.ToString() is { Length: > 0 } origin ? origin : null, context.RequestAborted);
                if (resolved.IsFailure)
                {
                    await RefuseAsync(context, resolved.Error!);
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

                using (WorkspaceContext.Begin(resolved.Value.Principal, role: null, resolved.Value.Apps))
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

        await RefuseAsync(context, StudioErrors.Create(StudioErrors.AuthRequired, "Sign in to use a workspace."));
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
