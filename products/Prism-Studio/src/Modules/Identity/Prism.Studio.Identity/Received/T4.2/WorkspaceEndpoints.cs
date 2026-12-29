using PrismRag.Abstractions.Access;
using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Endpoints;

/// <summary>
/// <c>/api/v1/workspaces</c> and <c>/api/v1/invitations</c> (FR-ID-010 to FR-ID-013): a user's workspaces, their
/// members and their invitations. Each endpoint sends one command or query for the signed-in user; the handler
/// checks the user's role in the workspace the path names, and a non-member is answered 404.
/// </summary>
internal static class WorkspaceEndpoints
{
    public static void Map(IEndpointRouteBuilder endpoints)
    {
        var workspaces = endpoints.MapGroup("/api/v1/workspaces").WithTags("Workspaces").RequireAuthorization().Protected();
        workspaces.MapGet("/", ListAsync).WithName("ListWorkspaces").Produces<IReadOnlyList<WorkspaceResponse>>().RequireSignedIn("The workspaces the caller is a member of.").ActsOutsideWorkspaces();
        workspaces.MapPost("/", CreateAsync).WithName("CreateWorkspace").Produces<WorkspaceResponse>(StatusCodes.Status201Created).Audited("workspace.create", "workspace").WithIdempotency().RequireSignedIn("Any user may create a workspace, which they own.");
        workspaces.MapGet("/{workspaceId}", GetAsync).WithName("GetWorkspace").Produces<WorkspaceResponse>().RequirePermission(Permission.Read);
        workspaces.MapPatch("/{workspaceId}", RenameAsync).WithName("RenameWorkspace").Produces<WorkspaceResponse>().Audited("workspace.rename", "workspace", "workspaceId").RequirePermission(Permission.ManageMembers);
        workspaces.MapDelete("/{workspaceId}", DeleteAsync).WithName("DeleteWorkspace").Produces(StatusCodes.Status202Accepted).Audited("workspace.delete", "workspace", "workspaceId").RequirePermission(Permission.ManageWorkspace);
        workspaces.MapPut("/{workspaceId}/mfa-policy", SetMfaPolicyAsync).WithName("SetWorkspaceMfaPolicy").Produces<WorkspaceResponse>().Audited("workspace.mfa_policy_change", "workspace", "workspaceId").RequirePermission(Permission.ManageWorkspace);
        workspaces.MapPost("/{workspaceId}/transfer", TransferAsync).WithName("TransferWorkspaceOwnership").Produces(StatusCodes.Status204NoContent).Audited("workspace.transfer", "workspace", "workspaceId").RequirePermission(Permission.ManageWorkspace);
        workspaces.MapPost("/{workspaceId}/leave", LeaveAsync).WithName("LeaveWorkspace").Produces(StatusCodes.Status204NoContent).Audited("workspace.member_leave", "workspace", "workspaceId").RequirePermission(Permission.Read);
        workspaces.MapGet("/{workspaceId}/members", ListMembersAsync).WithName("ListWorkspaceMembers").Produces<IReadOnlyList<MemberResponse>>().RequirePermission(Permission.Read);
        workspaces.MapPatch("/{workspaceId}/members/{userId}", ChangeRoleAsync).WithName("ChangeWorkspaceMemberRole").Produces(StatusCodes.Status204NoContent).Audited("workspace.member_role_change", "user", "userId").RequirePermission(Permission.ManageMembers);
        workspaces.MapDelete("/{workspaceId}/members/{userId}", RemoveMemberAsync).WithName("RemoveWorkspaceMember").Produces(StatusCodes.Status204NoContent).Audited("workspace.member_remove", "user", "userId").RequirePermission(Permission.ManageMembers);
        workspaces.MapGet("/{workspaceId}/invitations", ListInvitationsAsync).WithName("ListWorkspaceInvitations").Produces<IReadOnlyList<InvitationResponse>>().RequirePermission(Permission.ManageMembers);
        workspaces.MapPost("/{workspaceId}/invitations", InviteAsync).WithName("InviteWorkspaceMember").Produces<InvitationResponse>(StatusCodes.Status201Created).Audited("workspace.member_invite", "workspace", "workspaceId").RequirePermission(Permission.ManageMembers);
        workspaces.MapDelete("/{workspaceId}/invitations/{invitationId:guid}", RevokeAsync).WithName("RevokeWorkspaceInvitation").Produces(StatusCodes.Status204NoContent).Audited("workspace.invitation_revoke", "invitation", "invitationId").RequirePermission(Permission.ManageMembers);

        var invitations = endpoints.MapGroup("/api/v1/invitations").WithTags("Workspaces").Protected().ActsOutsideWorkspaces()
            .RequireSignedIn("The invitee acts on an invitation sent to their own address.");
        invitations.MapPost("/{token}/accept", AcceptAsync).WithName("AcceptInvitation").Produces<WorkspaceResponse>().Audited("workspace.invitation_accept");
        invitations.MapPost("/{token}/decline", DeclineAsync).WithName("DeclineInvitation").Produces(StatusCodes.Status204NoContent).Audited("workspace.invitation_decline");
    }

    private static async Task<IResult> ListAsync(HttpContext context, IDispatcher dispatcher) =>
        UserOf(context) is { } user
            ? (await dispatcher.QueryAsync(new ListMyWorkspacesQuery(user), context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : Unauthenticated();

    private static async Task<IResult> CreateAsync(CreateWorkspaceRequest request, HttpContext context, IDispatcher dispatcher)
    {
        if (UserOf(context) is not { } user)
        {
            return Unauthenticated();
        }

        var result = await dispatcher.SendAsync(new CreateWorkspaceCommand(user, request.Name), context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure ? result.Error.ToProblem() : Results.Created(new Uri($"/api/v1/workspaces/{result.Value.Id}", UriKind.Relative), result.Value);
    }

    private static async Task<IResult> GetAsync(string workspaceId, HttpContext context, IDispatcher dispatcher) =>
        Caller(context, workspaceId) is ({ } user, { } workspace)
            ? (await dispatcher.QueryAsync(new GetWorkspaceQuery(user, workspace), context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : Refused(context);

    private static async Task<IResult> RenameAsync(string workspaceId, RenameWorkspaceRequest request, HttpContext context, IDispatcher dispatcher) =>
        Caller(context, workspaceId) is ({ } user, { } workspace)
            ? (await dispatcher.SendAsync(new RenameWorkspaceCommand(user, workspace, request.Name), context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : Refused(context);

    private static async Task<IResult> SetMfaPolicyAsync(string workspaceId, WorkspaceMfaPolicyRequest request, HttpContext context, IDispatcher dispatcher) =>
        Caller(context, workspaceId) is ({ } user, { } workspace)
            ? (await dispatcher.SendAsync(new SetWorkspaceMfaPolicyCommand(user, workspace, request.RequireMfa), context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : Refused(context);

    private static async Task<IResult> DeleteAsync(string workspaceId, HttpContext context, IDispatcher dispatcher) =>
        Caller(context, workspaceId) is ({ } user, { } workspace)
            ? Accepted(await dispatcher.SendAsync(new DeleteWorkspaceCommand(user, workspace), context.RequestAborted).ConfigureAwait(false))
            : Refused(context);

    private static async Task<IResult> TransferAsync(string workspaceId, TransferOwnershipRequest request, HttpContext context, IDispatcher dispatcher) =>
        Caller(context, workspaceId) is ({ } user, { } workspace)
            ? Done(await dispatcher.SendAsync(new TransferOwnershipCommand(user, workspace, request.UserId), context.RequestAborted).ConfigureAwait(false))
            : Refused(context);

    private static async Task<IResult> ListMembersAsync(string workspaceId, HttpContext context, IDispatcher dispatcher) =>
        Caller(context, workspaceId) is ({ } user, { } workspace)
            ? (await dispatcher.QueryAsync(new ListMembersQuery(user, workspace), context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : Refused(context);

    private static async Task<IResult> ChangeRoleAsync(string workspaceId, string userId, ChangeMemberRoleRequest request, HttpContext context, IDispatcher dispatcher) =>
        Caller(context, workspaceId) is ({ } user, { } workspace) && UserId.TryParse(userId, out var member)
            ? Done(await dispatcher.SendAsync(new ChangeMemberRoleCommand(user, workspace, member, request.Role), context.RequestAborted).ConfigureAwait(false))
            : Refused(context);

    private static async Task<IResult> LeaveAsync(string workspaceId, HttpContext context, IDispatcher dispatcher) =>
        Caller(context, workspaceId) is ({ } user, { } workspace)
            ? Done(await dispatcher.SendAsync(new LeaveWorkspaceCommand(user, workspace), context.RequestAborted).ConfigureAwait(false))
            : Refused(context);

    // An owner or admin removing themselves leaves.
    private static async Task<IResult> RemoveMemberAsync(string workspaceId, string userId, HttpContext context, IDispatcher dispatcher)
    {
        if (Caller(context, workspaceId) is not ({ } user, { } workspace) || !UserId.TryParse(userId, out var member))
        {
            return Refused(context);
        }

        var result = member == user
            ? await dispatcher.SendAsync(new LeaveWorkspaceCommand(user, workspace), context.RequestAborted).ConfigureAwait(false)
            : await dispatcher.SendAsync(new RemoveMemberCommand(user, workspace, member), context.RequestAborted).ConfigureAwait(false);
        return Done(result);
    }

    private static async Task<IResult> ListInvitationsAsync(string workspaceId, HttpContext context, IDispatcher dispatcher) =>
        Caller(context, workspaceId) is ({ } user, { } workspace)
            ? (await dispatcher.QueryAsync(new ListInvitationsQuery(user, workspace), context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : Refused(context);

    private static async Task<IResult> InviteAsync(string workspaceId, InviteMemberRequest request, HttpContext context, IDispatcher dispatcher)
    {
        if (Caller(context, workspaceId) is not ({ } user, { } workspace))
        {
            return Refused(context);
        }

        var result = await dispatcher.SendAsync(new InviteMemberCommand(user, workspace, request.Email, request.Role), context.RequestAborted).ConfigureAwait(false);
        return result.IsFailure
            ? result.Error.ToProblem()
            : Results.Created(new Uri($"/api/v1/workspaces/{workspace}/invitations/{result.Value.Id}", UriKind.Relative), result.Value);
    }

    private static async Task<IResult> RevokeAsync(string workspaceId, Guid invitationId, HttpContext context, IDispatcher dispatcher) =>
        Caller(context, workspaceId) is ({ } user, { } workspace)
            ? Done(await dispatcher.SendAsync(new RevokeInvitationCommand(user, workspace, invitationId), context.RequestAborted).ConfigureAwait(false))
            : Refused(context);

    private static async Task<IResult> AcceptAsync(string token, HttpContext context, IDispatcher dispatcher) =>
        UserOf(context) is { } user
            ? (await dispatcher.SendAsync(new AcceptInvitationCommand(user, token), context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : Unauthenticated();

    private static async Task<IResult> DeclineAsync(string token, HttpContext context, IDispatcher dispatcher) =>
        UserOf(context) is { } user
            ? Done(await dispatcher.SendAsync(new DeclineInvitationCommand(user, token), context.RequestAborted).ConfigureAwait(false))
            : Unauthenticated();

    private static IResult Done(Result<bool> result) => result.IsFailure ? result.Error.ToProblem() : Results.NoContent();

    private static IResult Accepted(Result<bool> result) => result.IsFailure ? result.Error.ToProblem() : Results.Accepted();

    private static IResult Unauthenticated() => Error.Unauthenticated(IdentityErrorCodes.Required, "Sign in first.").ToProblem();

    // A malformed id names no workspace the caller is a member of: it is answered as a missing one.
    private static IResult Refused(HttpContext context) => UserOf(context) is null ? Unauthenticated() : WorkspaceErrors.NotFound.ToProblem();

    private static (UserId? User, WorkspaceId? Workspace) Caller(HttpContext context, string workspaceId) =>
        (UserOf(context), WorkspaceId.TryParse(workspaceId, out var workspace) ? workspace : null);

    private static UserId? UserOf(HttpContext context) =>
        UserId.TryParse(context.User.FindFirstValue(PrismRagClaimTypes.UserId), out var user) ? user : null;
}
