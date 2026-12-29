using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Messaging;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Application;

internal sealed record CreateWorkspaceCommand(UserId User, string Name) : ICommand<WorkspaceResponse>;

internal sealed record RenameWorkspaceCommand(UserId User, WorkspaceId Workspace, string Name) : ICommand<WorkspaceResponse>;

internal sealed record DeleteWorkspaceCommand(UserId User, WorkspaceId Workspace) : ICommand<bool>;

internal sealed record TransferOwnershipCommand(UserId User, WorkspaceId Workspace, UserId To) : ICommand<bool>;

internal sealed record InviteMemberCommand(UserId User, WorkspaceId Workspace, string Email, string? Role) : ICommand<InvitationResponse>;

internal sealed record AcceptInvitationCommand(UserId User, string Token) : ICommand<WorkspaceResponse>;

internal sealed record DeclineInvitationCommand(UserId User, string Token) : ICommand<bool>;

internal sealed record RevokeInvitationCommand(UserId User, WorkspaceId Workspace, Guid Invitation) : ICommand<bool>;

internal sealed record RemoveMemberCommand(UserId User, WorkspaceId Workspace, UserId Member) : ICommand<bool>;

internal sealed record LeaveWorkspaceCommand(UserId User, WorkspaceId Workspace) : ICommand<bool>;

internal sealed record ChangeMemberRoleCommand(UserId User, WorkspaceId Workspace, UserId Member, string Role) : ICommand<bool>;

internal sealed record SetWorkspaceMfaPolicyCommand(UserId User, WorkspaceId Workspace, bool RequireMfa) : ICommand<WorkspaceResponse>;

internal sealed record ListMyWorkspacesQuery(UserId User) : IQuery<IReadOnlyList<WorkspaceResponse>>;

internal sealed record GetWorkspaceQuery(UserId User, WorkspaceId Workspace) : IQuery<WorkspaceResponse>;

internal sealed record ListMembersQuery(UserId User, WorkspaceId Workspace) : IQuery<IReadOnlyList<MemberResponse>>;

internal sealed record ListInvitationsQuery(UserId User, WorkspaceId Workspace) : IQuery<IReadOnlyList<InvitationResponse>>;

/// <summary>The errors of the workspace handlers.</summary>
internal static class WorkspaceErrors
{
    // Not-found over forbidden (design document 07, section 3): a non-member learns nothing of the workspace.
    public static Error NotFound { get; } = Error.NotFound(WorkspaceErrorCodes.NotFound, "The workspace does not exist, or you are not a member of it.");

    public static Error Forbidden(string action) => Error.Forbidden(WorkspaceErrorCodes.Forbidden, $"Your role in this workspace does not allow you to {action}.");

    public static Error InvitationNotFound { get; } = Error.NotFound(WorkspaceErrorCodes.InvitationNotFound, "The invitation is not valid any more.");
}

/// <summary>Loads a workspace for a member, with the member's role checked against what the action needs.</summary>
internal static class WorkspaceAccess
{
    public static async Task<Result<Workspace>> LoadAsync(IdentityDbContext context, WorkspaceId id, UserId user, WorkspaceRole minimum, string action, CancellationToken cancellationToken)
    {
        var workspace = await context.Workspaces
            .Include(candidate => candidate.Members)
            .Include(candidate => candidate.Invitations)
            .AsSplitQuery()
            .SingleOrDefaultAsync(candidate => candidate.Id == id && candidate.DeletedAt == null, cancellationToken).ConfigureAwait(false);
        var role = workspace?.RoleOf(user);
        if (workspace is null || role is null)
        {
            return WorkspaceErrors.NotFound;
        }

        return role.Value.IsAtLeast(minimum) ? workspace : WorkspaceErrors.Forbidden(action);
    }

    /// <summary>A role from its wire name, other than owner, for a field.</summary>
    public static Result<WorkspaceRole> GrantableRole(string? name, WorkspaceRole fallback, string field)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return fallback;
        }

        return WorkspaceRoles.TryParse(name, out var role) && role != WorkspaceRole.Owner
            ? role
            : new ValidationError(field, "The role is admin, editor or viewer.");
    }

    public static WorkspaceResponse Response(Workspace workspace, WorkspaceRole role) =>
        new(workspace.Id, workspace.Name, workspace.IsPersonal, role.ToWireName(), workspace.OwnerUserId, workspace.CreatedAt, workspace.Settings.RequireMfa);
}

/// <summary>Creates a workspace owned by the caller (FR-ID-013: a user may belong to many).</summary>
internal sealed class CreateWorkspaceHandler(IdentityDbContext context, TimeProvider timeProvider) : ICommandHandler<CreateWorkspaceCommand, WorkspaceResponse>
{
    public Task<Result<WorkspaceResponse>> HandleAsync(CreateWorkspaceCommand command, CancellationToken cancellationToken)
    {
        var ids = new IdFactory(timeProvider);
        var workspace = Workspace.Create(WorkspaceId.New(ids), command.Name, command.User, isPersonal: false, ids.NewGuid(), timeProvider.GetUtcNow());
        if (workspace.IsFailure)
        {
            return Task.FromResult<Result<WorkspaceResponse>>(workspace.Error);
        }

        context.Workspaces.Add(workspace.Value);
        return Task.FromResult<Result<WorkspaceResponse>>(WorkspaceAccess.Response(workspace.Value, WorkspaceRole.Owner));
    }
}

/// <summary>Renames a workspace; owners and admins may.</summary>
internal sealed class RenameWorkspaceHandler(IdentityDbContext context) : ICommandHandler<RenameWorkspaceCommand, WorkspaceResponse>
{
    public async Task<Result<WorkspaceResponse>> HandleAsync(RenameWorkspaceCommand command, CancellationToken cancellationToken)
    {
        var workspace = await WorkspaceAccess.LoadAsync(context, command.Workspace, command.User, WorkspaceRole.Admin, "rename it", cancellationToken).ConfigureAwait(false);
        if (workspace.IsFailure)
        {
            return workspace.Error;
        }

        var renamed = workspace.Value.Rename(command.Name);
        return renamed.IsFailure ? renamed.Error : WorkspaceAccess.Response(workspace.Value, workspace.Value.RoleOf(command.User)!.Value);
    }
}

/// <summary>
/// Deletes a workspace; only its owner may. Nobody can enter it from then on; <see cref="WorkspaceDeletionRequested"/>
/// is published, and the deletion job removes its index records, blobs and rows and records the completion (design
/// document 02, section 11).
/// </summary>
internal sealed class DeleteWorkspaceHandler(IdentityDbContext context, IJobScheduler jobs, TimeProvider timeProvider) : ICommandHandler<DeleteWorkspaceCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(DeleteWorkspaceCommand command, CancellationToken cancellationToken)
    {
        var workspace = await WorkspaceAccess.LoadAsync(context, command.Workspace, command.User, WorkspaceRole.Owner, "delete it", cancellationToken).ConfigureAwait(false);
        if (workspace.IsFailure)
        {
            return workspace.Error;
        }

        var others = await context.Memberships.AnyAsync(member => member.UserId == command.User && member.WorkspaceId != command.Workspace, cancellationToken).ConfigureAwait(false);
        var deleted = workspace.Value.Delete(others, timeProvider.GetUtcNow());
        if (deleted.IsFailure)
        {
            return deleted.Error;
        }

        jobs.Schedule(context, WorkspaceDeletionJob.Envelope(command.Workspace, command.User, new IdFactory(timeProvider)));
        return true;
    }
}

/// <summary>Hands a workspace to another member; only its owner may.</summary>
internal sealed class TransferOwnershipHandler(IdentityDbContext context, TimeProvider timeProvider) : ICommandHandler<TransferOwnershipCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(TransferOwnershipCommand command, CancellationToken cancellationToken)
    {
        var workspace = await WorkspaceAccess.LoadAsync(context, command.Workspace, command.User, WorkspaceRole.Owner, "transfer it", cancellationToken).ConfigureAwait(false);
        if (workspace.IsFailure)
        {
            return workspace.Error;
        }

        var transferred = workspace.Value.TransferTo(command.To, timeProvider.GetUtcNow());
        return transferred.IsFailure ? transferred.Error : true;
    }
}

/// <summary>
/// Invites an address (FR-ID-011); owners and admins may. The link goes to the address by email; an installation
/// without email gives it to the inviter instead. An address that belongs to a member is refused.
/// </summary>
internal sealed class InviteMemberHandler(IdentityDbContext context, IEmailSender email, IdentityModuleOptions options, TimeProvider timeProvider) :
    ICommandHandler<InviteMemberCommand, InvitationResponse>
{
    public async Task<Result<InvitationResponse>> HandleAsync(InviteMemberCommand command, CancellationToken cancellationToken)
    {
        var workspace = await WorkspaceAccess.LoadAsync(context, command.Workspace, command.User, WorkspaceRole.Admin, "invite members", cancellationToken).ConfigureAwait(false);
        if (workspace.IsFailure)
        {
            return workspace.Error;
        }

        var address = EmailAddress.Normalise(command.Email);
        if (address.IsFailure)
        {
            return address.Error;
        }

        var role = WorkspaceAccess.GrantableRole(command.Role, WorkspaceRole.Editor, "role");
        if (role.IsFailure)
        {
            return role.Error;
        }

        var existing = await context.Users.Where(user => user.Email == address.Value).Select(user => (UserId?)user.Id).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        if (existing is { } member && workspace.Value.RoleOf(member) is not null)
        {
            return Error.Conflict(WorkspaceErrorCodes.AlreadyMember, "This address belongs to a member already.");
        }

        var now = timeProvider.GetUtcNow();
        var token = Tokens.New();
        var invitation = workspace.Value.Invite(new IdFactory(timeProvider).NewGuid(), address.Value, role.Value, Tokens.Hash(token), command.User, now, options.InvitationLifetime);
        if (invitation.IsFailure)
        {
            return invitation.Error;
        }

        var link = Links.Of(options, "accept-invitation", token);
        string? handedOver = null;
        if (email.IsConfigured)
        {
            // The invitee has no profile yet, so the invitation is in the inviter's language.
            var culture = CultureInfo.CurrentUICulture;
            var message = EmailTemplates.Render(
                EmailTemplates.Invitation,
                address.Value,
                culture,
                new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["workspace"] = workspace.Value.Name,
                    ["role"] = EmailTemplates.RoleName(role.Value, culture),
                    ["days"] = options.InvitationLifetime.TotalDays.ToString("0", culture),
                    ["link"] = link,
                });
            await email.SendAsync(message, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            handedOver = link;
        }

        return Invitations.Response(invitation.Value, now) with { Link = handedOver };
    }
}

/// <summary>The invitation a token opens, with its workspace and the signed-in user.</summary>
internal static class InvitationLookup
{
    public static async Task<Result<(Workspace Workspace, Invitation Invitation, User User)>> FindAsync(IdentityDbContext context, string? token, UserId userId, CancellationToken cancellationToken)
    {
        var user = await context.Users.SingleOrDefaultAsync(candidate => candidate.Id == userId, cancellationToken).ConfigureAwait(false);
        if (user is null || string.IsNullOrWhiteSpace(token))
        {
            return WorkspaceErrors.InvitationNotFound;
        }

        var hash = Tokens.Hash(token);
        var workspaceId = await context.Invitations.Where(invitation => invitation.TokenHash == hash).Select(invitation => (WorkspaceId?)invitation.WorkspaceId).SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var workspace = workspaceId is null
            ? null
            : await context.Workspaces.Include(candidate => candidate.Members).Include(candidate => candidate.Invitations).AsSplitQuery()
                .SingleOrDefaultAsync(candidate => candidate.Id == workspaceId && candidate.DeletedAt == null, cancellationToken).ConfigureAwait(false);
        var invitation = workspace?.Invitations.SingleOrDefault(candidate => candidate.TokenHash == hash);
        return workspace is null || invitation is null ? WorkspaceErrors.InvitationNotFound : (workspace, invitation, user);
    }
}

/// <summary>Accepts an invitation for the signed-in user, whose address it must have been sent to.</summary>
internal sealed class AcceptInvitationHandler(IdentityDbContext context, TimeProvider timeProvider) : ICommandHandler<AcceptInvitationCommand, WorkspaceResponse>
{
    public async Task<Result<WorkspaceResponse>> HandleAsync(AcceptInvitationCommand command, CancellationToken cancellationToken)
    {
        var found = await InvitationLookup.FindAsync(context, command.Token, command.User, cancellationToken).ConfigureAwait(false);
        if (found.IsFailure)
        {
            return found.Error;
        }

        var (workspace, invitation, user) = found.Value;
        var membership = workspace.Accept(invitation, user.Id, user.Email, new IdFactory(timeProvider).NewGuid(), timeProvider.GetUtcNow());
        return membership.IsFailure ? membership.Error : WorkspaceAccess.Response(workspace, membership.Value.Role);
    }
}

/// <summary>Declines an invitation for the signed-in user, whose address it must have been sent to.</summary>
internal sealed class DeclineInvitationHandler(IdentityDbContext context, TimeProvider timeProvider) : ICommandHandler<DeclineInvitationCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(DeclineInvitationCommand command, CancellationToken cancellationToken)
    {
        var found = await InvitationLookup.FindAsync(context, command.Token, command.User, cancellationToken).ConfigureAwait(false);
        if (found.IsFailure)
        {
            return found.Error;
        }

        var (workspace, invitation, user) = found.Value;
        var declined = workspace.Decline(invitation, user.Email, timeProvider.GetUtcNow());
        return declined.IsFailure ? declined.Error : true;
    }
}

/// <summary>Revokes a pending invitation; owners and admins may.</summary>
internal sealed class RevokeInvitationHandler(IdentityDbContext context, TimeProvider timeProvider) : ICommandHandler<RevokeInvitationCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(RevokeInvitationCommand command, CancellationToken cancellationToken)
    {
        var workspace = await WorkspaceAccess.LoadAsync(context, command.Workspace, command.User, WorkspaceRole.Admin, "revoke invitations", cancellationToken).ConfigureAwait(false);
        if (workspace.IsFailure)
        {
            return workspace.Error;
        }

        var revoked = workspace.Value.Revoke(command.Invitation, timeProvider.GetUtcNow());
        return revoked.IsFailure ? revoked.Error : true;
    }
}

/// <summary>Removes a member; owners and admins may. The member loses access with the next request.</summary>
internal sealed class RemoveMemberHandler(IdentityDbContext context, TimeProvider timeProvider) : ICommandHandler<RemoveMemberCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(RemoveMemberCommand command, CancellationToken cancellationToken)
    {
        var workspace = await WorkspaceAccess.LoadAsync(context, command.Workspace, command.User, WorkspaceRole.Admin, "remove members", cancellationToken).ConfigureAwait(false);
        if (workspace.IsFailure)
        {
            return workspace.Error;
        }

        var removed = workspace.Value.Remove(command.Member, timeProvider.GetUtcNow());
        return removed.IsFailure ? removed.Error : true;
    }
}

/// <summary>Lets a member leave; the owner transfers the workspace first.</summary>
internal sealed class LeaveWorkspaceHandler(IdentityDbContext context, TimeProvider timeProvider) : ICommandHandler<LeaveWorkspaceCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(LeaveWorkspaceCommand command, CancellationToken cancellationToken)
    {
        var workspace = await WorkspaceAccess.LoadAsync(context, command.Workspace, command.User, WorkspaceRole.Viewer, "leave it", cancellationToken).ConfigureAwait(false);
        if (workspace.IsFailure)
        {
            return workspace.Error;
        }

        var left = workspace.Value.Remove(command.User, timeProvider.GetUtcNow());
        return left.IsFailure ? left.Error : true;
    }
}

/// <summary>Changes a member's role; owners and admins may.</summary>
internal sealed class ChangeMemberRoleHandler(IdentityDbContext context, TimeProvider timeProvider) : ICommandHandler<ChangeMemberRoleCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(ChangeMemberRoleCommand command, CancellationToken cancellationToken)
    {
        var role = string.IsNullOrWhiteSpace(command.Role)
            ? new ValidationError("role", "The role is admin, editor or viewer.")
            : WorkspaceAccess.GrantableRole(command.Role, WorkspaceRole.Viewer, "role");
        if (role.IsFailure)
        {
            return role.Error;
        }

        var workspace = await WorkspaceAccess.LoadAsync(context, command.Workspace, command.User, WorkspaceRole.Admin, "change roles", cancellationToken).ConfigureAwait(false);
        if (workspace.IsFailure)
        {
            return workspace.Error;
        }

        var changed = workspace.Value.ChangeRole(command.Member, role.Value, timeProvider.GetUtcNow());
        return changed.IsFailure ? changed.Error : true;
    }
}

/// <summary>The workspaces the user is a member of, the personal one first.</summary>
internal sealed class ListMyWorkspacesHandler(IdentityDbContext context) : IQueryHandler<ListMyWorkspacesQuery, IReadOnlyList<WorkspaceResponse>>
{
    public async Task<Result<IReadOnlyList<WorkspaceResponse>>> HandleAsync(ListMyWorkspacesQuery query, CancellationToken cancellationToken)
    {
        var rows = await context.Memberships.AsNoTracking()
            .Where(member => member.UserId == query.User)
            .Join(context.Workspaces.Where(workspace => workspace.DeletedAt == null), member => member.WorkspaceId, workspace => workspace.Id, (member, workspace) => new { workspace, member.Role })
            .OrderByDescending(row => row.workspace.IsPersonal).ThenBy(row => row.workspace.Name).ThenBy(row => row.workspace.Id)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(row => WorkspaceAccess.Response(row.workspace, row.Role)).ToList();
    }
}

/// <summary>
/// Requires a second factor of a workspace's members, or no longer (FR-ID-005); only its owner may, and only with a
/// second factor of their own, so that the owner is not shut out by their own setting. A personal workspace cannot.
/// </summary>
internal sealed class SetWorkspaceMfaPolicyHandler(IdentityDbContext context, TimeProvider timeProvider) : ICommandHandler<SetWorkspaceMfaPolicyCommand, WorkspaceResponse>
{
    public async Task<Result<WorkspaceResponse>> HandleAsync(SetWorkspaceMfaPolicyCommand command, CancellationToken cancellationToken)
    {
        var workspace = await WorkspaceAccess.LoadAsync(context, command.Workspace, command.User, WorkspaceRole.Owner, "change its security", cancellationToken).ConfigureAwait(false);
        if (workspace.IsFailure)
        {
            return workspace.Error;
        }

        if (command.RequireMfa && !workspace.Value.IsPersonal)
        {
            var owner = await context.Users.SingleAsync(user => user.Id == command.User, cancellationToken).ConfigureAwait(false);
            if ((await MfaService.MethodsAsync(context, owner, cancellationToken).ConfigureAwait(false)).Count == 0)
            {
                return Error.Conflict(WorkspaceErrorCodes.MfaEnrolFirst, "Set up a second factor of your own first, so that the requirement does not shut you out.");
            }
        }

        var set = workspace.Value.SetRequireMfa(command.RequireMfa, timeProvider.GetUtcNow());
        return set.IsFailure ? set.Error : WorkspaceAccess.Response(workspace.Value, WorkspaceRole.Owner);
    }
}

/// <summary>One workspace, for a member.</summary>
internal sealed class GetWorkspaceHandler(IdentityDbContext context) : IQueryHandler<GetWorkspaceQuery, WorkspaceResponse>
{
    public async Task<Result<WorkspaceResponse>> HandleAsync(GetWorkspaceQuery query, CancellationToken cancellationToken)
    {
        var workspace = await WorkspaceAccess.LoadAsync(context, query.Workspace, query.User, WorkspaceRole.Viewer, "see it", cancellationToken).ConfigureAwait(false);
        return workspace.IsFailure ? workspace.Error : WorkspaceAccess.Response(workspace.Value, workspace.Value.RoleOf(query.User)!.Value);
    }
}

/// <summary>The members of a workspace, for any member.</summary>
internal sealed class ListMembersHandler(IdentityDbContext context) : IQueryHandler<ListMembersQuery, IReadOnlyList<MemberResponse>>
{
    public async Task<Result<IReadOnlyList<MemberResponse>>> HandleAsync(ListMembersQuery query, CancellationToken cancellationToken)
    {
        var workspace = await WorkspaceAccess.LoadAsync(context, query.Workspace, query.User, WorkspaceRole.Viewer, "see its members", cancellationToken).ConfigureAwait(false);
        if (workspace.IsFailure)
        {
            return workspace.Error;
        }

        var members = await context.Memberships.AsNoTracking()
            .Where(member => member.WorkspaceId == query.Workspace)
            .Join(context.Users, member => member.UserId, user => user.Id, (member, user) => new { member, user.Email, user.DisplayName })
            .ToListAsync(cancellationToken).ConfigureAwait(false);

        // By rank, which the stored names do not sort by, then by name.
        return members.OrderByDescending(row => row.member.Role).ThenBy(row => row.DisplayName, StringComparer.CurrentCulture).Select(row => new MemberResponse(row.member.UserId, row.Email, row.DisplayName, row.member.Role.ToWireName(), row.member.JoinedAt)).ToList();
    }
}

/// <summary>The invitations of a workspace, newest first, for owners and admins.</summary>
internal sealed class ListInvitationsHandler(IdentityDbContext context, TimeProvider timeProvider) : IQueryHandler<ListInvitationsQuery, IReadOnlyList<InvitationResponse>>
{
    public async Task<Result<IReadOnlyList<InvitationResponse>>> HandleAsync(ListInvitationsQuery query, CancellationToken cancellationToken)
    {
        var workspace = await WorkspaceAccess.LoadAsync(context, query.Workspace, query.User, WorkspaceRole.Admin, "see its invitations", cancellationToken).ConfigureAwait(false);
        if (workspace.IsFailure)
        {
            return workspace.Error;
        }

        var now = timeProvider.GetUtcNow();
        return workspace.Value.Invitations.OrderByDescending(invitation => invitation.CreatedAt).ThenByDescending(invitation => invitation.Id).Select(invitation => Invitations.Response(invitation, now)).ToList();
    }
}

internal static class Invitations
{
    public static InvitationResponse Response(Invitation invitation, DateTimeOffset now) =>
        new(invitation.Id, invitation.Email, invitation.Role.ToWireName(), invitation.StatusName(now), invitation.InvitedBy, invitation.CreatedAt, invitation.ExpiresAt);
}

/// <summary>
/// Gives every new user a personal workspace, with the user as its owner (FR-ID-010): the bootstrap administrator
/// too. It reacts to <see cref="UserRegistered"/>, which the save that created the user wrote to the outbox; a
/// repeat of the event, or a user who has a personal workspace already, changes nothing.
/// </summary>
internal sealed class PersonalWorkspaceProvisioner(IdentityDbContext identity, TimeProvider timeProvider) : IIntegrationEventHandler<UserRegistered>
{
    /// <summary>The consumer's name, which its inbox records and its bus subscription carry.</summary>
    public const string Consumer = "identity.personal_workspace";

    /// <summary>The name a personal workspace starts with; its owner may rename it.</summary>
    public const string DefaultName = "Personal";

    public async Task<Result> HandleAsync(UserRegistered integrationEvent, IntegrationEventContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(integrationEvent);
        if (await identity.Workspaces.AnyAsync(workspace => workspace.OwnerUserId == integrationEvent.UserId && workspace.IsPersonal && workspace.DeletedAt == null, cancellationToken).ConfigureAwait(false))
        {
            return Result.Success();
        }

        var ids = new IdFactory(timeProvider);
        var workspace = Workspace.Create(WorkspaceId.New(ids), DefaultName, integrationEvent.UserId, isPersonal: true, ids.NewGuid(), timeProvider.GetUtcNow());
        if (workspace.IsFailure)
        {
            return workspace.Error;
        }

        identity.Workspaces.Add(workspace.Value);
        return Result.Success();
    }
}
