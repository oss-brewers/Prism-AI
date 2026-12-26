using PrismRag.Abstractions.Access;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Tenancy;

/// <summary>The codes of the problems <see cref="WorkspaceResolutionMiddleware"/> answers with.</summary>
public static class WorkspaceResolutionCodes
{
    /// <summary>The header does not hold a workspace id.</summary>
    public const string Invalid = "workspace.invalid";

    /// <summary>A workspace is named, but nobody is signed in.</summary>
    public const string Unauthenticated = "workspace.unauthenticated";

    /// <summary>The credential is bound to another workspace than the one the header names.</summary>
    public const string Mismatch = "workspace.mismatch";

    /// <summary>The workspace does not exist, or the user is not a member of it (answered 404).</summary>
    public const string NotMember = "workspace.not_member";
}


/// <summary>
/// Marks a route that acts outside any workspace, on the caller's own account, such as the profile or signing out: a
/// workspace that refuses the caller (<see cref="IWorkspaceAccessPolicy"/>) does not refuse it, so that a member blocked
/// for want of a second factor can still set one up while the client names the workspace.
/// </summary>
public sealed class OutsideWorkspaceEndpoint
{
    /// <summary>The one instance.</summary>
    public static OutsideWorkspaceEndpoint Instance { get; } = new();
}

/// <summary>Declares a route that acts outside any workspace.</summary>
public static class OutsideWorkspaceExtensions
{
    /// <summary>The route acts on the caller's own account, outside any workspace.</summary>
    public static TBuilder ActsOutsideWorkspaces<TBuilder>(this TBuilder builder)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(OutsideWorkspaceEndpoint.Instance);
}

/// <summary>
/// Opens the workspace scope of a request (design document 07, step 7 of the pipeline). The workspace comes
/// from the credential when it is bound to one, such as an API key, and otherwise from the
/// <c>X-Workspace-Id</c> header, in which case the user's membership is checked and a non-member is answered 404.
/// A signed-in user who names no workspace acts in the personal one; any other request that names none runs
/// without a scope and sees no workspace's data. A member the workspace asks more of, such as a second factor
/// (<see cref="IWorkspaceAccessPolicy"/>), is answered 403 with the policy's code; a personal workspace asks nothing more.
/// </summary>
public sealed class WorkspaceResolutionMiddleware : IMiddleware
{
    /// <summary>Resolves the workspace and runs the rest of the pipeline inside its scope.</summary>
    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);

        var header = context.Request.Headers[WorkspaceHeaders.WorkspaceId].ToString();
        var bound = context.User.FindFirstValue(PrismRagClaimTypes.Workspace);
        if (header.Length == 0 && bound is null)
        {
            await PersonalAsync(context, next).ConfigureAwait(false);
            return;
        }

        WorkspaceId? named = null;
        if (header.Length > 0)
        {
            if (!WorkspaceId.TryParse(header, out var parsed))
            {
                await RefuseAsync(context, StatusCodes.Status400BadRequest, WorkspaceResolutionCodes.Invalid, $"The {WorkspaceHeaders.WorkspaceId} header does not hold a workspace id.").ConfigureAwait(false);
                return;
            }

            named = parsed;
        }

        // A credential bound to a workspace may have no user (an embed token); a header needs a signed-in user.
        UserId? user = UserId.TryParse(context.User.FindFirstValue(PrismRagClaimTypes.UserId), out var signedIn) ? signedIn : null;
        if (context.User.Identity?.IsAuthenticated != true || (bound is null && user is null))
        {
            await RefuseAsync(context, StatusCodes.Status401Unauthorized, WorkspaceResolutionCodes.Unauthenticated, "A workspace can be named only by a signed-in user or a key.").ConfigureAwait(false);
            return;
        }

        WorkspaceId workspace;
        WorkspaceRole? role;
        if (bound is not null && WorkspaceId.TryParse(bound, out var boundWorkspace))
        {
            if (named is { } other && other != boundWorkspace)
            {
                await RefuseAsync(context, StatusCodes.Status403Forbidden, WorkspaceResolutionCodes.Mismatch, "The credential belongs to another workspace than the one named.").ConfigureAwait(false);
                return;
            }

            workspace = boundWorkspace;
            role = WorkspaceRoles.TryParse(context.User.FindFirstValue(PrismRagClaimTypes.WorkspaceRole), out var granted) ? granted : null;
        }
        else if (named is not { } chosen || user is not { } member)
        {
            // A credential that names a workspace badly, and no header with a user to fall back on.
            await RefuseAsync(context, StatusCodes.Status401Unauthorized, WorkspaceResolutionCodes.Unauthenticated, "The credential does not name a workspace.").ConfigureAwait(false);
            return;
        }
        else
        {
            workspace = chosen;
            var membership = context.RequestServices.GetService<IWorkspaceMembership>();
            role = membership is null ? null : await membership.RoleOfAsync(member, workspace, context.RequestAborted).ConfigureAwait(false);
            if (role is null)
            {
                // Not-found over forbidden (design document 07, section 3): a non-member learns nothing of the workspace.
                await RefuseAsync(context, StatusCodes.Status404NotFound, WorkspaceResolutionCodes.NotMember, "The workspace does not exist, or you are not a member of it.").ConfigureAwait(false);
                return;
            }
        }

        // A workspace may ask more of a member than the membership, such as a second factor (FR-ID-005). A route that
        // acts outside any workspace, such as the profile where the second factor is set up, runs without the scope.
        if (user is { } acting && context.RequestServices.GetService<IWorkspaceAccessPolicy>() is { } policy
            && await policy.CheckAsync(context.User, acting, workspace, context.RequestAborted).ConfigureAwait(false) is { } refused)
        {
            if (context.GetEndpoint()?.Metadata.GetMetadata<OutsideWorkspaceEndpoint>() is not null)
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            await RefuseAsync(context, StatusCodes.Status403Forbidden, refused.Code, refused.Message).ConfigureAwait(false);
            return;
        }

        using (WorkspaceScope.Begin(workspace, user, role))
        {
            await next(context).ConfigureAwait(false);
        }
    }

    // A signed-in user who names no workspace acts in the personal one (FR-ID-013), when the lookup knows it.
    private static async Task PersonalAsync(HttpContext context, RequestDelegate next)
    {
        if (context.User.Identity?.IsAuthenticated == true
            && UserId.TryParse(context.User.FindFirstValue(PrismRagClaimTypes.UserId), out var user)
            && context.RequestServices.GetService<IMembershipLookup>() is { } lookup
            && await lookup.PersonalWorkspaceOfAsync(user, context.RequestAborted).ConfigureAwait(false) is { } personal
            && await lookup.RoleOfAsync(user, personal, context.RequestAborted).ConfigureAwait(false) is { } role)
        {
            using (WorkspaceScope.Begin(personal, user, role))
            {
                await next(context).ConfigureAwait(false);
            }

            return;
        }

        await next(context).ConfigureAwait(false);
    }

    private static async Task RefuseAsync(HttpContext context, int status, string code, string detail)
    {
        context.Response.StatusCode = status;
        var problems = context.RequestServices.GetService<IProblemDetailsService>();
        if (problems is null)
        {
            return;
        }

        var problem = new ProblemDetails { Status = status, Title = "The workspace could not be resolved", Detail = detail };
        problem.Extensions["code"] = code;
        await problems.TryWriteAsync(new ProblemDetailsContext { HttpContext = context, ProblemDetails = problem }).ConfigureAwait(false);
    }
}
