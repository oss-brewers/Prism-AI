using PrismRag.Abstractions.Messaging;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Identity.Contracts;

/// <summary>A request to create a workspace, of which the caller becomes the owner.</summary>
/// <param name="Name">The workspace's name.</param>
public sealed record CreateWorkspaceRequest(string Name);

/// <summary>A request to rename a workspace.</summary>
/// <param name="Name">The new name.</param>
public sealed record RenameWorkspaceRequest(string Name);

/// <summary>A request to hand a workspace to another of its members.</summary>
/// <param name="UserId">The member who becomes the owner; the owner until now becomes an admin.</param>
public sealed record TransferOwnershipRequest(UserId UserId);

/// <summary>A request to invite someone to a workspace by email.</summary>
/// <param name="Email">The address the invitation is sent to; only the account with it can accept.</param>
/// <param name="Role">The role the invitation grants: <c>admin</c>, <c>editor</c> (the default) or <c>viewer</c>.</param>
public sealed record InviteMemberRequest(string Email, string? Role = null);

/// <summary>A request to change a member's role.</summary>
/// <param name="Role">The new role: <c>admin</c>, <c>editor</c> or <c>viewer</c>.</param>
public sealed record ChangeMemberRoleRequest(string Role);

/// <summary>A workspace as one of its members sees it.</summary>
/// <param name="Id">The workspace's id, to send in the <c>X-Workspace-Id</c> header.</param>
/// <param name="Name">The name.</param>
/// <param name="IsPersonal">Whether it is the owner's personal workspace.</param>
/// <param name="Role">The caller's role in it.</param>
/// <param name="OwnerUserId">The owner.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="RequireMfa">Whether its members need a second factor to act in it (FR-ID-005).</param>
public sealed record WorkspaceResponse(WorkspaceId Id, string Name, bool IsPersonal, string Role, UserId OwnerUserId, DateTimeOffset CreatedAt, bool RequireMfa = false);

/// <summary>A request to require a second factor of a workspace's members, or no longer (FR-ID-005).</summary>
/// <param name="RequireMfa">Whether members need a second factor to act in the workspace.</param>
public sealed record WorkspaceMfaPolicyRequest(bool RequireMfa);

/// <summary>A member of a workspace.</summary>
/// <param name="UserId">The member.</param>
/// <param name="Email">The member's email address.</param>
/// <param name="DisplayName">The member's name.</param>
/// <param name="Role">The member's role.</param>
/// <param name="JoinedAt">When the member joined.</param>
public sealed record MemberResponse(UserId UserId, string Email, string DisplayName, string Role, DateTimeOffset JoinedAt);

/// <summary>An invitation to a workspace.</summary>
/// <param name="Id">The invitation's id.</param>
/// <param name="Email">The invited address.</param>
/// <param name="Role">The role it grants.</param>
/// <param name="Status">Its state: <c>pending</c>, <c>accepted</c>, <c>declined</c>, <c>revoked</c> or <c>expired</c>.</param>
/// <param name="InvitedBy">Who invited.</param>
/// <param name="CreatedAt">When it was made.</param>
/// <param name="ExpiresAt">When it can no longer be accepted.</param>
/// <param name="Link">
/// The link to accept it, only when the installation sends no email: the inviter passes it on. With email, the
/// link goes only to the invited address.
/// </param>
public sealed record InvitationResponse(Guid Id, string Email, string Role, string Status, UserId InvitedBy, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, string? Link = null);

/// <summary>A workspace was created; personal workspaces too.</summary>
/// <param name="WorkspaceId">The workspace.</param>
/// <param name="Name">Its name.</param>
/// <param name="OwnerUserId">Its owner.</param>
/// <param name="IsPersonal">Whether it is the owner's personal workspace.</param>
public sealed record WorkspaceCreated(WorkspaceId WorkspaceId, string Name, UserId OwnerUserId, bool IsPersonal) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "identity.workspace_created";
}

/// <summary>
/// A workspace was deleted: nobody can enter it any more, and each module removes what it holds for it, by its
/// <c>workspace_id</c> (design document 02, section 11).
/// </summary>
/// <param name="WorkspaceId">The workspace.</param>
public sealed record WorkspaceDeletionRequested(WorkspaceId WorkspaceId) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "identity.workspace_deletion_requested";
}

/// <summary>
/// Removes what a module keeps of a deleted workspace outside its tables: the index records of its datasets and
/// memories, by their scope. The workspace's deletion job (WP-9.1) runs every registered eraser before it removes the
/// workspace's blobs by their prefix and its rows by <c>workspace_id</c> (design document 02, section 11).
/// </summary>
public interface IWorkspaceDataEraser
{
    /// <summary>A name for the logs and the audit record.</summary>
    string Name { get; }

    /// <summary>
    /// Removes what the module keeps of the workspace outside its rows, in a system scope; the rows are still there to
    /// read. It can run again after a failure, so it removes what is left and does not fail on what is gone.
    /// </summary>
    Task EraseAsync(WorkspaceId workspace, CancellationToken cancellationToken);
}

/// <summary>A user became a member of a workspace: its creator, or an invitee who accepted.</summary>
/// <param name="WorkspaceId">The workspace.</param>
/// <param name="UserId">The member.</param>
/// <param name="Role">The member's role, by its wire name.</param>
public sealed record MemberJoined(WorkspaceId WorkspaceId, UserId UserId, string Role) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "identity.member_joined";
}

/// <summary>A user stopped being a member of a workspace: removed, or left.</summary>
/// <param name="WorkspaceId">The workspace.</param>
/// <param name="UserId">The former member.</param>
public sealed record MemberRemoved(WorkspaceId WorkspaceId, UserId UserId) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "identity.member_removed";
}

/// <summary>A member's role changed, by a change of role or a transfer of ownership.</summary>
/// <param name="WorkspaceId">The workspace.</param>
/// <param name="UserId">The member.</param>
/// <param name="PreviousRole">The role before, by its wire name.</param>
/// <param name="Role">The role now, by its wire name.</param>
public sealed record MemberRoleChanged(WorkspaceId WorkspaceId, UserId UserId, string PreviousRole, string Role) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "identity.member_role_changed";
}

/// <summary>
/// The cached lookup of memberships that workspace resolution and authorization use. Entries live for a minute
/// at most, and a change of membership evicts them on every host at once.
/// </summary>
public interface IMembershipLookup : IWorkspaceMembership
{
    /// <summary>The user's personal workspace, or null when the user has none (any more).</summary>
    Task<WorkspaceId?> PersonalWorkspaceOfAsync(UserId user, CancellationToken cancellationToken);
}

/// <summary>
/// The workspaces of the platform, for work of the scheduler that goes through each of them, such as the purge of
/// temporary blobs past their retention (WP-9.3).
/// </summary>
public interface IWorkspaceDirectory
{
    /// <summary>The ids of every workspace that is not deleted.</summary>
    Task<IReadOnlyList<WorkspaceId>> ListAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Whether the workspace exists and is not deleted: false from the moment its deletion is requested, before its data
    /// is removed, so that work arriving late for it writes nothing more (NFR-PRIV-003).
    /// </summary>
    Task<bool> IsActiveAsync(WorkspaceId workspace, CancellationToken cancellationToken);
}

/// <summary>The stable codes of the workspace errors.</summary>
public static class WorkspaceErrorCodes
{
    /// <summary>The request acts in no workspace: name one with <c>X-Workspace-Id</c>.</summary>
    public const string Required = "workspace.required";

    /// <summary>The workspace does not exist, or the caller is not a member of it.</summary>
    public const string NotFound = "workspace.not_found";

    /// <summary>The caller's role does not allow the action.</summary>
    public const string Forbidden = "workspace.forbidden";

    /// <summary>The owner cannot be removed, leave, or have the role changed; ownership is transferred instead.</summary>
    public const string OwnerFixed = "workspace.owner_fixed";

    /// <summary>A personal workspace cannot be transferred, nor deleted while it is its owner's only workspace.</summary>
    public const string PersonalFixed = "workspace.personal_fixed";

    /// <summary>The user is not a member of the workspace.</summary>
    public const string MemberNotFound = "workspace.member_not_found";

    /// <summary>The user is a member already.</summary>
    public const string AlreadyMember = "workspace.already_member";

    /// <summary>The invitation does not exist, or is no longer pending.</summary>
    public const string InvitationNotFound = "invitation.not_found";

    /// <summary>The invitation has expired.</summary>
    public const string InvitationExpired = "invitation.expired";

    /// <summary>The invitation was sent to another address than the signed-in user's.</summary>
    public const string InvitationForAnother = "invitation.other_address";

    /// <summary>
    /// The workspace requires a second factor (FR-ID-005), and the caller has none, or signed in without it: set one up
    /// in the profile, or sign in again with it.
    /// </summary>
    public const string MfaRequired = "workspace.mfa_required";

    /// <summary>Requiring a second factor of the members needs one of your own first, so that you are not shut out.</summary>
    public const string MfaEnrolFirst = "workspace.mfa_enrol_first";
}
