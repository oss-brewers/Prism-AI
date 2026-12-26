using PrismRag.Abstractions.Access;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Endpoints;

/// <summary>
/// <c>/api/v1/admin/users</c> and <c>/api/v1/admin/workspaces</c> (FR-ADM-001): the administration of every account and
/// workspace, for platform administrators only, each change audited. The Identity module maps them, as it keeps the
/// users, their sessions and the workspaces.
/// </summary>
internal static class UserAdministrationEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var users = endpoints.MapApiGroup("admin/users", "Administration").Protected();
        users.MapGet("/", ListUsersAsync).WithName("ListUsers").Produces<AdminUserPage>()
            .RequirePlatformAdmin("Every account of the platform.");
        users.MapPost("/", CreateUserAsync).WithName("CreateUser").Produces<AdminUserResponse>(StatusCodes.Status201Created)
            .RequirePlatformAdmin("Creates an account for someone.").Audited("admin.user_create", "user");
        users.MapPost("/{userId}/activate", ActivateAsync).WithName("ActivateUser").Produces<AdminUserResponse>()
            .RequirePlatformAdmin("Lets a deactivated user sign in again.").Audited("admin.user_activate", "user", "userId");
        users.MapPost("/{userId}/deactivate", DeactivateAsync).WithName("DeactivateUser").Produces<AdminUserResponse>()
            .RequirePlatformAdmin("Stops a user from signing in and ends their sessions.").Audited("admin.user_deactivate", "user", "userId");
        users.MapPost("/{userId}/password", ResetPasswordAsync).WithName("AdminResetPassword").Produces(StatusCodes.Status204NoContent)
            .RequirePlatformAdmin("Sets a user's password and ends their sessions.").Audited("admin.user_password_reset", "user", "userId");
        users.MapPut("/{userId}/platform-admin", GrantAdminAsync).WithName("GrantPlatformAdmin").Produces<AdminUserResponse>()
            .RequirePlatformAdmin("Makes a user a platform administrator.").Audited("admin.platform_admin_grant", "user", "userId");
        users.MapDelete("/{userId}/platform-admin", RevokeAdminAsync).WithName("RevokePlatformAdmin").Produces<AdminUserResponse>()
            .RequirePlatformAdmin("Makes a user no longer a platform administrator and ends their sessions.").Audited("admin.platform_admin_revoke", "user", "userId");
        users.MapDelete("/{userId}/mfa", ResetMfaAsync).WithName("ResetUserMfa").Produces(StatusCodes.Status204NoContent)
            .RequirePlatformAdmin("Removes the second factors of a user who lost them, and ends their sessions.").Audited("admin.user_mfa_reset", "user", "userId");
        users.MapDelete("/{userId}", DeleteUserAsync).WithName("AdminDeleteUser").Produces(StatusCodes.Status202Accepted)
            .RequirePlatformAdmin("Deletes a user's account and, by a job, their personal data.").Audited("admin.user_delete", "user", "userId");

        var workspaces = endpoints.MapApiGroup("admin/workspaces", "Administration").Protected();
        workspaces.MapGet("/", ListWorkspacesAsync).WithName("ListAllWorkspaces").Produces<AdminWorkspacePage>()
            .RequirePlatformAdmin("Every workspace of the platform.");
        workspaces.MapDelete("/{workspaceId}", DeleteWorkspaceAsync).WithName("AdminDeleteWorkspace").Produces(StatusCodes.Status202Accepted)
            .RequirePlatformAdmin("Deletes a workspace and, by a job, its data.").Audited("admin.workspace_delete", "workspace", "workspaceId");
    }

    private static async Task<IResult> ResetMfaAsync(string userId, HttpContext context, IDispatcher dispatcher)
    {
        if (!UserId.TryParse(userId, out var user))
        {
            return Error.NotFound(IdentityErrorCodes.UserNotFound, "The user does not exist.").ToProblem();
        }

        var result = await dispatcher.SendAsync(new ResetUserMfaCommand(user), context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure ? result.Error.ToProblem() : Results.NoContent();
    }

    private static async Task<IResult> ListUsersAsync(HttpContext context, IDispatcher dispatcher, string? search = null, string? status = null, string? cursor = null, int limit = 50) =>
        (await dispatcher.QueryAsync(new ListUsersQuery(search, status, cursor, limit), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> CreateUserAsync(CreateUserRequest request, HttpContext context, IDispatcher dispatcher)
    {
        var result = await dispatcher.SendAsync(new AdminCreateUserCommand(request.Email, request.DisplayName, request.Password, request.IsPlatformAdmin), context.RequestAborted).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        context.SetAuditTarget(result.Value.Id.ToString());
        return Results.Created(new Uri($"/api/v1/admin/users/{result.Value.Id}", UriKind.Relative), result.Value);
    }

    private static Task<IResult> ActivateAsync(string userId, HttpContext context, IDispatcher dispatcher) => SetActiveAsync(userId, true, context, dispatcher);

    private static Task<IResult> DeactivateAsync(string userId, HttpContext context, IDispatcher dispatcher) => SetActiveAsync(userId, false, context, dispatcher);

    private static async Task<IResult> SetActiveAsync(string userId, bool active, HttpContext context, IDispatcher dispatcher) =>
        UserId.TryParse(userId, out var user)
            ? (await dispatcher.SendAsync(new SetUserActiveCommand(user, active), context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : NotFound();

    private static async Task<IResult> ResetPasswordAsync(string userId, AdminResetPasswordRequest request, HttpContext context, IDispatcher dispatcher) =>
        UserId.TryParse(userId, out var user)
            ? Done(await dispatcher.SendAsync(new AdminResetPasswordCommand(user, request.NewPassword), context.RequestAborted).ConfigureAwait(false))
            : NotFound();

    private static Task<IResult> GrantAdminAsync(string userId, HttpContext context, IDispatcher dispatcher) => SetAdminAsync(userId, true, context, dispatcher);

    private static Task<IResult> RevokeAdminAsync(string userId, HttpContext context, IDispatcher dispatcher) => SetAdminAsync(userId, false, context, dispatcher);

    private static async Task<IResult> SetAdminAsync(string userId, bool grant, HttpContext context, IDispatcher dispatcher) =>
        UserId.TryParse(userId, out var user)
            ? (await dispatcher.SendAsync(new SetPlatformAdminCommand(user, grant), context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : NotFound();

    private static async Task<IResult> DeleteUserAsync(string userId, HttpContext context, IDispatcher dispatcher) =>
        UserId.TryParse(userId, out var user)
            ? Accepted(await dispatcher.SendAsync(new AdminDeleteUserCommand(user), context.RequestAborted).ConfigureAwait(false))
            : NotFound();

    private static async Task<IResult> ListWorkspacesAsync(HttpContext context, IDispatcher dispatcher, string? search = null, string? cursor = null, int limit = 50) =>
        (await dispatcher.QueryAsync(new ListAllWorkspacesQuery(search, cursor, limit), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteWorkspaceAsync(string workspaceId, HttpContext context, IDispatcher dispatcher) =>
        WorkspaceId.TryParse(workspaceId, out var workspace) && UserId.TryParse(context.User.FindFirstValue(PrismRagClaimTypes.UserId), out var administrator)
            ? Accepted(await dispatcher.SendAsync(new AdminDeleteWorkspaceCommand(workspace, administrator), context.RequestAborted).ConfigureAwait(false))
            : WorkspaceErrors.NotFound.ToProblem();

    private static IResult Done(Result<bool> result) => result.IsFailure ? result.Error.ToProblem() : Results.NoContent();

    private static IResult Accepted(Result<bool> result) => result.IsFailure ? result.Error.ToProblem() : Results.Accepted();

    private static IResult NotFound() => IdentityErrors.UserNotFound.ToProblem();
}
