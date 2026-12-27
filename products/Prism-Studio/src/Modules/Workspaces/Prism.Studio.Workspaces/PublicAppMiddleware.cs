using System.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Telemetry;
using Prism.Studio.Workspaces.Credentials;

namespace Prism.Studio.Workspaces;

/// <summary>The caller of a public route of a shared or embedded app (T9.2; L08, sections 1.2 and 2; design 08, section 2.4):
/// <c>/api/v1/public/apps/{token}/…</c> names its embed token, which names the app, and the app names the workspace. The token is found by its
/// prefix and compared in constant time; a request comes from one of its origins, or from Studio's own embedded page, which the page's
/// <c>frame-ancestors</c> lets a site frame only from those origins. An unknown, revoked or expired token and a request from another origin are
/// answered alike. The scope opened is the token's alone: its principal, <c>embed:&lt;prefix&gt;</c>, with its one app, and no member's session,
/// whatever cookie the request carries. A page of a listed origin that calls the routes itself is answered with the headers of CORS.</summary>
public sealed class PublicAppMiddleware(RequestDelegate next, ILogger<PublicAppMiddleware> logger)
{
    /// <summary>The prefix of the public routes of apps.</summary>
    public const string Prefix = "/api/v1/public/apps/";

    private const string AllowedHeaders = "Accept, Content-Type, Idempotency-Key, Last-Event-ID";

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

        var token = Uri.UnescapeDataString(path[Prefix.Length..].Split('/', 2)[0]);
        if (context.RequestServices.GetService(typeof(CredentialStore)) is not CredentialStore store)
        {
            await WorkspaceRequestMiddleware.RefuseAsync(context, StudioErrors.Create(StudioErrors.NotFound, "There is nothing at this address."));
            return;
        }

        var resolved = await store.ResolveEmbedAsync(token, context.RequestAborted);
        if (resolved.IsFailure || !EmbedOrigins.Admits(context.Request, resolved.Value.Origins))
        {
            await WorkspaceRequestMiddleware.RefuseAsync(context, StudioErrors.Create(StudioErrors.AuthRequired, "The credential is not valid."));
            return;
        }

        var caller = resolved.Value;
        if (EmbedOrigins.IsCrossOrigin(context.Request))
        {
            // A listed origin's own page: it may read the answer, with the visitor's cookie.
            var headers = context.Response.Headers;
            headers.AccessControlAllowOrigin = EmbedOrigins.Of(context.Request);
            headers.AccessControlAllowCredentials = "true";
            headers.AccessControlExposeHeaders = "Retry-After, X-Trace-Id";
            headers.Vary = "Origin";
            if (HttpMethods.IsOptions(context.Request.Method))
            {
                headers.AccessControlAllowMethods = "GET, POST";
                headers.AccessControlAllowHeaders = AllowedHeaders;
                headers.AccessControlMaxAge = "600";
                context.Response.StatusCode = StatusCodes.Status204NoContent;
                return;
            }
        }

        Activity.Current?.SetTag(StudioTelemetry.TenantAttribute, caller.Principal.Workspace.Value);
        using var logScope = logger.BeginScope(StudioTelemetry.LogScope(caller.Principal.Workspace.Value));
        using (WorkspaceContext.Begin(caller.Principal, role: null, [caller.App]))
        {
            await next(context);
        }
    }
}
