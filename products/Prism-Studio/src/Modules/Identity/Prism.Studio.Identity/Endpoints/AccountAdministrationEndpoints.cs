using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Dispatching;
using Prism.Studio.Kernel.Ids;
using Prism.Studio.Kernel.Paging;

namespace Prism.Studio.Identity.Endpoints;

using Error = Prism.Studio.Kernel.Error;

/// <summary>
/// <c>/api/v1/admin/users</c> (design 12, section 6.13; L08, section 2): every account of the deployment, for its operators only, each change
/// recorded in the system chain as <c>studio.identity.admin.*</c> with the account as its target, named as a sign-in's record names it. Received
/// from Prism-RAG's routes of FR-ADM-001 and made Studio's: an account is named by the id <c>GET /me</c> gives, an action is a verb after a
/// colon, and an operator neither creates accounts nor sets passwords (people register, are invited or are provisioned, and reset their own
/// password by email).
/// </summary>
internal static class AccountAdministrationEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var users = endpoints.MapApiGroup("admin/users", "Administration").Protected().ActsOutsideWorkspaces();
        users.MapGet("/", ListAsync).WithName("AdminListUsers").Produces<Page<AdminUserView>>()
            .WithSummary("Every account of the deployment, by name: searched by name or address, with its state, second factors, last sign-in and workspaces.")
            .RequirePlatformAdmin("Every account of the deployment.");
        users.MapGet("/{user}", GetAsync).WithName("AdminGetUser").Produces<AdminUserView>()
            .WithSummary("One account, with its state, second factors, last sign-in and workspaces.")
            .RequirePlatformAdmin("One account of the deployment.");
        users.MapPost("/{user}:disable", DisableAsync).WithName("AdminDisableUser").Produces<AdminUserView>()
            .WithSummary("Stops an account signing in and ends its sessions; never the operator's own, nor the last active operator's.")
            .RequirePlatformAdmin("Stops an account signing in.").Audited("admin.user_disable", "user");
        users.MapPost("/{user}:enable", EnableAsync).WithName("AdminEnableUser").Produces<AdminUserView>()
            .WithSummary("Lets a disabled account sign in again.")
            .RequirePlatformAdmin("Lets a disabled account sign in again.").Audited("admin.user_enable", "user");
        users.MapPost("/{user}:reset-mfa", ResetMfaAsync).WithName("AdminResetUserMfa").Produces<AdminUserView>()
            .WithSummary("Removes every second factor of an account whose person lost them, and ends its sessions; never the operator's own.")
            .RequirePlatformAdmin("Removes the second factors of a person who lost them.").Audited("admin.user_mfa_reset", "user");
        users.MapPost("/{user}:end-sessions", EndSessionsAsync).WithName("AdminEndUserSessions").Produces<AdminUserView>()
            .WithSummary("Ends every session of an account, on every host; the account may sign in again.")
            .RequirePlatformAdmin("Ends an account's sessions.").Audited("admin.user_sessions_end", "user");
        users.MapPut("/{user}/operator", GrantOperatorAsync).WithName("AdminGrantOperator").Produces<AdminUserView>()
            .WithSummary("Makes an account an operator of the deployment; its sessions end, so that it signs in again as one.")
            .RequirePlatformAdmin("Makes an account an operator.").Audited("admin.operator_grant", "user");
        users.MapDelete("/{user}/operator", RevokeOperatorAsync).WithName("AdminRevokeOperator").Produces<AdminUserView>()
            .WithSummary("Makes an account no longer an operator and ends its sessions; never the operator's own, nor the last active operator's.")
            .RequirePlatformAdmin("Makes an account no longer an operator.").Audited("admin.operator_revoke", "user");
        users.MapDelete("/{user}", DeleteAsync).WithName("AdminDeleteUser").Produces(StatusCodes.Status204NoContent)
            .WithSummary("Deletes an account: it stops at once, and the person is erased in each of their workspaces. Refused for the operator's own account, the last active operator's, and the only owner of a workspace.")
            .RequirePlatformAdmin("Deletes an account.").Audited("admin.user_delete", "user");
    }

    private static async Task<IResult> ListAsync(HttpContext context, AccountAdministration accounts, string? search = null, string? state = null, string? cursor = null, int? limit = null) =>
        (await accounts.ListAsync(search, state, cursor, limit, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> GetAsync(string user, HttpContext context, AccountAdministration accounts) =>
        Account(user) is { } id ? (await accounts.GetAsync(id, context.RequestAborted).ConfigureAwait(false)).ToHttpResult() : NotFound();

    private static Task<IResult> DisableAsync(string user, HttpContext context, AccountAdministration accounts) =>
        ChangeAsync(user, context, accounts, (id, by) => accounts.DisableAsync(id, by, context.RequestAborted));

    private static Task<IResult> EnableAsync(string user, HttpContext context, AccountAdministration accounts) =>
        ChangeAsync(user, context, accounts, (id, _) => accounts.EnableAsync(id, context.RequestAborted));

    private static Task<IResult> ResetMfaAsync(string user, HttpContext context, AccountAdministration accounts, IDispatcher dispatcher) =>
        ChangeAsync(user, context, accounts, async (id, by) =>
        {
            var allowed = AccountAdministration.MayResetMfa(id, by);
            return allowed.IsFailure ? allowed : await dispatcher.SendAsync(new ResetUserMfaCommand(id), context.RequestAborted).ConfigureAwait(false);
        });

    private static Task<IResult> EndSessionsAsync(string user, HttpContext context, AccountAdministration accounts) =>
        ChangeAsync(user, context, accounts, (id, _) => accounts.EndSessionsAsync(id, context.RequestAborted));

    private static Task<IResult> GrantOperatorAsync(string user, HttpContext context, AccountAdministration accounts) =>
        ChangeAsync(user, context, accounts, (id, by) => accounts.SetOperatorAsync(id, by, isOperator: true, context.RequestAborted));

    private static Task<IResult> RevokeOperatorAsync(string user, HttpContext context, AccountAdministration accounts) =>
        ChangeAsync(user, context, accounts, (id, by) => accounts.SetOperatorAsync(id, by, isOperator: false, context.RequestAborted));

    private static async Task<IResult> DeleteAsync(string user, HttpContext context, AccountAdministration accounts)
    {
        if (Operator(context) is not { } by)
        {
            return Unauthenticated();
        }

        if (Account(user) is not { } id)
        {
            return NotFound();
        }

        context.SetAuditTarget(id.ToString());
        var deleted = await accounts.DeleteAsync(id, by, context.RequestAborted).ConfigureAwait(false);
        return deleted.IsFailure ? deleted.Error.ToProblem() : Results.NoContent();
    }

    // A change of an account, answered with the account as it now is.
    private static async Task<IResult> ChangeAsync(string user, HttpContext context, AccountAdministration accounts, Func<UserId, UserId, Task<Kernel.Result<bool>>> change)
    {
        if (Operator(context) is not { } by)
        {
            return Unauthenticated();
        }

        if (Account(user) is not { } id)
        {
            return NotFound();
        }

        context.SetAuditTarget(id.ToString());
        var changed = await change(id, by).ConfigureAwait(false);
        return changed.IsFailure ? changed.Error.ToProblem() : (await accounts.GetAsync(id, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();
    }

    // The account a route names: the id GET /me gives, or the identifier's own text form.
    private static UserId? Account(string text) =>
        Guid.TryParse(text, out var value) && value != Guid.Empty ? new UserId(value) : UserId.TryParse(text, out var id) ? id : null;

    private static UserId? Operator(HttpContext context) =>
        UserId.TryParse(context.User.FindFirstValue(IdentityClaimTypes.UserId), out var user) ? user : null;

    private static IResult NotFound() => IdentityErrors.UserNotFound.ToProblem();

    private static IResult Unauthenticated() => Error.Unauthenticated(IdentityErrorCodes.Required, "Sign in first.").ToProblem();
}
