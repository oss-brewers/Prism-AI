using Prism.Studio.Identity.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Domain;

/// <summary>A workspace was created, with its owner as its first member.</summary>
internal sealed record WorkspaceOpened(WorkspaceId WorkspaceId, string Name, UserId Owner, bool IsPersonal, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A workspace was deleted.</summary>
internal sealed record WorkspaceClosed(WorkspaceId WorkspaceId, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A user became a member.</summary>
internal sealed record MemberAdded(WorkspaceId WorkspaceId, UserId UserId, WorkspaceRole Role, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A member was removed or left.</summary>
internal sealed record MemberDropped(WorkspaceId WorkspaceId, UserId UserId, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A member's role changed.</summary>
internal sealed record MemberRoleSet(WorkspaceId WorkspaceId, UserId UserId, WorkspaceRole Previous, WorkspaceRole Role, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>Where an invitation stands. <c>expired</c> is not stored: a pending invitation past its time is expired.</summary>
internal enum InvitationStatus
{
    Pending,
    Accepted,
    Declined,
    Revoked,
}

/// <summary>How a member came to be one.</summary>
internal enum MembershipSource
{
    /// <summary>By creating the workspace, accepting an invitation or being added by hand.</summary>
    Manual,

    /// <summary>
    /// By being in a directory group that an administrator mapped to a role in the workspace (FR-ID-007). The groups
    /// keep such a membership up to date, and remove it when no mapped group has the user any more.
    /// </summary>
    Group,
}

/// <summary>A workspace's settings, as the <c>settings</c> column keeps them (design document 02).</summary>
/// <param name="RequireMfa">Whether its members need a second factor to act in it (FR-ID-005).</param>
internal sealed record WorkspaceSettings(bool RequireMfa = false)
{
    /// <summary>What a new workspace starts with.</summary>
    public static WorkspaceSettings Default { get; } = new();
}

/// <summary>A workspace's requirement of a second factor changed.</summary>
internal sealed record WorkspaceMfaPolicyChanged(WorkspaceId WorkspaceId, bool RequireMfa, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A user's membership of a workspace, with a role.</summary>
internal sealed class Membership
{
    public Membership(Guid id, WorkspaceId workspaceId, UserId userId, WorkspaceRole role, DateTimeOffset joinedAt, MembershipSource source = MembershipSource.Manual)
    {
        Id = id;
        WorkspaceId = workspaceId;
        UserId = userId;
        Role = role;
        JoinedAt = joinedAt;
        Source = source;
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public UserId UserId { get; private set; }

    public WorkspaceRole Role { get; internal set; }

    public DateTimeOffset JoinedAt { get; private set; }

    /// <summary>How the member came to be one; directory groups manage only the memberships they made.</summary>
    public MembershipSource Source { get; internal set; }
}

/// <summary>An invitation by email. It grants nothing until the account with that address accepts it. Only the token's hash is kept.</summary>
internal sealed class Invitation
{
    public Invitation(Guid id, WorkspaceId workspaceId, string email, WorkspaceRole role, string tokenHash, UserId invitedBy, DateTimeOffset createdAt, DateTimeOffset expiresAt)
    {
        Id = id;
        WorkspaceId = workspaceId;
        Email = email;
        Role = role;
        TokenHash = tokenHash;
        InvitedBy = invitedBy;
        CreatedAt = createdAt;
        ExpiresAt = expiresAt;
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    /// <summary>The normalised address invited.</summary>
    public string Email { get; private set; }

    public WorkspaceRole Role { get; private set; }

    /// <summary>The SHA-256 of the token, as hex.</summary>
    public string TokenHash { get; private set; }

    public UserId InvitedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset ExpiresAt { get; private set; }

    public InvitationStatus Status { get; private set; }

    /// <summary>When it was accepted, declined or revoked.</summary>
    public DateTimeOffset? ClosedAt { get; private set; }

    /// <summary>Whether it can still be accepted or declined now.</summary>
    public bool IsOpen(DateTimeOffset now) => Status == InvitationStatus.Pending && now < ExpiresAt;

    /// <summary>The state as the API shows it: a pending invitation past its time is expired.</summary>
    public string StatusName(DateTimeOffset now) => Status == InvitationStatus.Pending && now >= ExpiresAt
        ? "expired"
        : Status switch
        {
            InvitationStatus.Pending => "pending",
            InvitationStatus.Accepted => "accepted",
            InvitationStatus.Declined => "declined",
            _ => "revoked",
        };

    internal void Close(InvitationStatus status, DateTimeOffset now)
    {
        Status = status;
        ClosedAt = now;
    }
}

/// <summary>
/// A workspace, the boundary of tenancy (FR-ID-010 to FR-ID-013): its members with their roles and its
/// invitations. It always has exactly one owner, who can be neither removed nor demoted except by handing the
/// workspace to another member. A personal workspace belongs to its user: it cannot be handed on.
/// </summary>
internal sealed class Workspace : AggregateRoot<WorkspaceId>
{
    /// <summary>The longest name.</summary>
    public const int MaximumNameLength = 100;

    private readonly List<Membership> _members = [];
    private readonly List<Invitation> _invitations = [];

    private Workspace(WorkspaceId id, string name, UserId owner, bool isPersonal, DateTimeOffset now)
        : base(id)
    {
        Name = name;
        OwnerUserId = owner;
        IsPersonal = isPersonal;
        CreatedAt = now;
    }

    private Workspace()
        : base(default)
    {
    }

    public string Name { get; private set; } = string.Empty;

    public UserId OwnerUserId { get; private set; }

    public bool IsPersonal { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>When it was deleted; a deleted workspace has no members any more and nobody enters it.</summary>
    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>Its settings, such as whether it requires a second factor.</summary>
    public WorkspaceSettings Settings { get; private set; } = WorkspaceSettings.Default;

    public IReadOnlyList<Membership> Members => _members;

    public IReadOnlyList<Invitation> Invitations => _invitations;

    /// <summary>Creates a workspace with its owner as its only member.</summary>
    public static Result<Workspace> Create(WorkspaceId id, string name, UserId owner, bool isPersonal, Guid membershipId, DateTimeOffset now)
    {
        var checkedName = CheckName(name);
        if (checkedName.IsFailure)
        {
            return checkedName.Error;
        }

        var workspace = new Workspace(id, checkedName.Value, owner, isPersonal, now);
        workspace._members.Add(new Membership(membershipId, id, owner, WorkspaceRole.Owner, now));
        workspace.AddDomainEvent(new WorkspaceOpened(id, checkedName.Value, owner, isPersonal, now));
        workspace.AddDomainEvent(new MemberAdded(id, owner, WorkspaceRole.Owner, now));
        return workspace;
    }

    /// <summary>The user's role, or null when the user is not a member.</summary>
    public WorkspaceRole? RoleOf(UserId user) => _members.Find(member => member.UserId == user)?.Role;

    /// <summary>Renames the workspace.</summary>
    public Result Rename(string name)
    {
        var checkedName = CheckName(name);
        if (checkedName.IsFailure)
        {
            return checkedName.Error;
        }

        Name = checkedName.Value;
        return Result.Success();
    }

    /// <summary>
    /// Invites an address with a role, which cannot be owner. A pending invitation of the same address is revoked,
    /// so that only the newest link works. The caller checks that the address is not a member's.
    /// </summary>
    public Result<Invitation> Invite(Guid id, string normalisedEmail, WorkspaceRole role, string tokenHash, UserId invitedBy, DateTimeOffset now, TimeSpan lifetime)
    {
        if (role == WorkspaceRole.Owner)
        {
            return new ValidationError("role", "Invite as admin, editor or viewer; ownership is transferred.");
        }

        foreach (var pending in _invitations.Where(invitation => invitation.Status == InvitationStatus.Pending && invitation.Email == normalisedEmail))
        {
            pending.Close(InvitationStatus.Revoked, now);
        }

        var invitation = new Invitation(id, Id, normalisedEmail, role, tokenHash, invitedBy, now, now + lifetime);
        _invitations.Add(invitation);
        return invitation;
    }

    /// <summary>Accepts an open invitation for the user with its address: the user joins with the invited role.</summary>
    public Result<Membership> Accept(Invitation invitation, UserId user, string userEmail, Guid membershipId, DateTimeOffset now)
    {
        var open = CheckOpen(invitation, userEmail, now);
        if (open.IsFailure)
        {
            return open.Error;
        }

        var added = Add(membershipId, user, invitation.Role, now);
        if (added.IsFailure)
        {
            return added.Error;
        }

        invitation.Close(InvitationStatus.Accepted, now);
        return added;
    }

    /// <summary>Declines an open invitation for the user with its address.</summary>
    public Result Decline(Invitation invitation, string userEmail, DateTimeOffset now)
    {
        var open = CheckOpen(invitation, userEmail, now);
        if (open.IsFailure)
        {
            return open.Error;
        }

        invitation.Close(InvitationStatus.Declined, now);
        return Result.Success();
    }

    /// <summary>Revokes a pending invitation.</summary>
    public Result Revoke(Guid invitationId, DateTimeOffset now)
    {
        var invitation = _invitations.Find(candidate => candidate.Id == invitationId);
        if (invitation is null || invitation.Status != InvitationStatus.Pending)
        {
            return Error.NotFound(WorkspaceErrorCodes.InvitationNotFound, "There is no pending invitation with this id.");
        }

        invitation.Close(InvitationStatus.Revoked, now);
        return Result.Success();
    }

    /// <summary>
    /// Requires a second factor of its members, or no longer (FR-ID-005). A personal workspace has one member, who
    /// decides for themselves by setting one up, so it cannot require it.
    /// </summary>
    public Result SetRequireMfa(bool require, DateTimeOffset now)
    {
        if (IsPersonal && require)
        {
            return Error.Conflict(WorkspaceErrorCodes.PersonalFixed, "A personal workspace cannot require a second factor; set one up in your profile instead.");
        }

        if (Settings.RequireMfa != require)
        {
            Settings = Settings with { RequireMfa = require };
            AddDomainEvent(new WorkspaceMfaPolicyChanged(Id, require, now));
        }

        return Result.Success();
    }

    /// <summary>Adds a member with a role other than owner. A member cannot be added twice.</summary>
    public Result<Membership> Add(Guid membershipId, UserId user, WorkspaceRole role, DateTimeOffset now, MembershipSource source = MembershipSource.Manual)
    {
        if (role == WorkspaceRole.Owner)
        {
            return new ValidationError("role", "A workspace has one owner; ownership is transferred.");
        }

        if (RoleOf(user) is not null)
        {
            return Error.Conflict(WorkspaceErrorCodes.AlreadyMember, "The user is a member already.");
        }

        var membership = new Membership(membershipId, Id, user, role, now, source);
        _members.Add(membership);
        AddDomainEvent(new MemberAdded(Id, user, role, now));
        return membership;
    }

    /// <summary>Removes a member, or lets one leave. The owner can do neither.</summary>
    public Result Remove(UserId user, DateTimeOffset now)
    {
        var member = _members.Find(candidate => candidate.UserId == user);
        if (member is null)
        {
            return Error.NotFound(WorkspaceErrorCodes.MemberNotFound, "The user is not a member of this workspace.");
        }

        if (member.Role == WorkspaceRole.Owner)
        {
            return Error.Conflict(WorkspaceErrorCodes.OwnerFixed, "The owner cannot be removed or leave. Transfer the workspace to another member first.");
        }

        _members.Remove(member);
        AddDomainEvent(new MemberDropped(Id, user, now));
        return Result.Success();
    }

    /// <summary>
    /// Changes a member's role. The owner's role is not changed this way, nor is anyone made owner. A change by hand of
    /// a membership a directory group made takes it over: the groups leave it alone from then on.
    /// </summary>
    public Result ChangeRole(UserId user, WorkspaceRole role, DateTimeOffset now, bool byGroup = false)
    {
        var member = _members.Find(candidate => candidate.UserId == user);
        if (member is null)
        {
            return Error.NotFound(WorkspaceErrorCodes.MemberNotFound, "The user is not a member of this workspace.");
        }

        if (member.Role == WorkspaceRole.Owner || role == WorkspaceRole.Owner)
        {
            return Error.Conflict(WorkspaceErrorCodes.OwnerFixed, "Ownership changes only by a transfer to another member.");
        }

        if (!byGroup)
        {
            member.Source = MembershipSource.Manual;
        }

        if (member.Role != role)
        {
            var previous = member.Role;
            member.Role = role;
            AddDomainEvent(new MemberRoleSet(Id, user, previous, role, now));
        }

        return Result.Success();
    }

    /// <summary>Hands the workspace to another member, who becomes the owner; the previous owner becomes an admin.</summary>
    public Result TransferTo(UserId user, DateTimeOffset now)
    {
        if (IsPersonal)
        {
            return Error.Conflict(WorkspaceErrorCodes.PersonalFixed, "A personal workspace belongs to its user and cannot be transferred.");
        }

        var next = _members.Find(candidate => candidate.UserId == user);
        if (next is null)
        {
            return Error.NotFound(WorkspaceErrorCodes.MemberNotFound, "Transfer the workspace to one of its members.");
        }

        if (next.Role == WorkspaceRole.Owner)
        {
            return Result.Success();
        }

        var owner = _members.Single(candidate => candidate.Role == WorkspaceRole.Owner);
        var previous = next.Role;
        owner.Role = WorkspaceRole.Admin;
        next.Role = WorkspaceRole.Owner;
        OwnerUserId = user;
        AddDomainEvent(new MemberRoleSet(Id, user, previous, WorkspaceRole.Owner, now));
        AddDomainEvent(new MemberRoleSet(Id, owner.UserId, WorkspaceRole.Owner, WorkspaceRole.Admin, now));
        return Result.Success();
    }

    /// <summary>
    /// Deletes the workspace: its memberships and invitations end at once, and the modules remove its data. A
    /// personal workspace is deleted only when its owner has another workspace (the caller says).
    /// </summary>
    public Result Delete(bool ownerHasAnotherWorkspace, DateTimeOffset now)
    {
        if (IsPersonal && !ownerHasAnotherWorkspace)
        {
            return Error.Conflict(WorkspaceErrorCodes.PersonalFixed, "A personal workspace cannot be deleted while it is its owner's only workspace.");
        }

        foreach (var member in _members.ToList())
        {
            _members.Remove(member);
            AddDomainEvent(new MemberDropped(Id, member.UserId, now));
        }

        foreach (var invitation in _invitations.Where(invitation => invitation.Status == InvitationStatus.Pending))
        {
            invitation.Close(InvitationStatus.Revoked, now);
        }

        DeletedAt = now;
        AddDomainEvent(new WorkspaceClosed(Id, now));
        return Result.Success();
    }

    private Result CheckOpen(Invitation invitation, string userEmail, DateTimeOffset now)
    {
        if (invitation.WorkspaceId != Id || invitation.Status != InvitationStatus.Pending)
        {
            return Error.NotFound(WorkspaceErrorCodes.InvitationNotFound, "The invitation is not valid any more.");
        }

        if (!invitation.IsOpen(now))
        {
            return Error.Conflict(WorkspaceErrorCodes.InvitationExpired, "The invitation has expired. Ask for a new one.");
        }

        if (!string.Equals(invitation.Email, userEmail, StringComparison.Ordinal))
        {
            return Error.Forbidden(WorkspaceErrorCodes.InvitationForAnother, "The invitation was sent to another address. Sign in with the account of the invited address.");
        }

        return Result.Success();
    }

    private static Result<string> CheckName(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        return trimmed.Length is 0 or > MaximumNameLength
            ? new ValidationError("name", $"Enter a name of 1 to {MaximumNameLength} characters.")
            : trimmed;
    }
}
