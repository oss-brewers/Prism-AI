using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Prism.Studio.Kernel;

namespace Prism.Studio.Workspaces;

/// <summary>The workspace of a request (L08, section 2): the path <c>/api/v1/workspaces/{workspace}/…</c> names it, never a header. In single
/// mode the principal is the implicit owner of the one workspace; in multi mode it comes from sign-in (T4.1), and until then a request is
/// refused as unauthenticated. The scope is open for the rest of the request.</summary>
public sealed class WorkspaceRequestMiddleware(RequestDelegate next, StudioTenancyOptions tenancy)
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

        if (tenancy.Mode == TenancyMode.Single)
        {
            if (workspace != tenancy.SingleWorkspace)
            {
                await RefuseAsync(context, StudioErrors.Create(StudioErrors.NotFound, "There is no such workspace."));
                return;
            }

            using (WorkspaceContext.Begin(new Principal(workspace, StudioTenancyOptions.ImplicitOwner, PrincipalKind.User), WorkspaceRole.Owner))
            {
                await next(context);
            }

            return;
        }

        await RefuseAsync(context, StudioErrors.Create(StudioErrors.AuthRequired, "Sign in to use a workspace."));
    }

    /// <summary>Writes an error as problem details (L09, section 6).</summary>
    public static async Task RefuseAsync(HttpContext context, Error error)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(error);
        context.Response.StatusCode = StudioErrors.StatusOf(error.Kind);
        context.Response.ContentType = "application/problem+json";
        await JsonSerializer.SerializeAsync(context.Response.Body, new
        {
            type = $"https://prism.example/errors/{error.Code}",
            title = error.Message,
            status = context.Response.StatusCode,
            code = error.Code,
            retryable = error.Retryable,
        }, cancellationToken: context.RequestAborted);
    }
}
