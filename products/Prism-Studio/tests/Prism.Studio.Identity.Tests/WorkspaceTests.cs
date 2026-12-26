using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Tests;

[Trait("Category", "Unit")]
public sealed class WorkspaceTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 26, 9, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan _week = TimeSpan.FromDays(7);
    private static readonly UserId _owner = UserId.New();
    private static readonly UserId _member = UserId.New();

    [Fact]
    public void Create__a_new_workspace__has_its_creator_as_its_one_owner_and_says_so()
    {
        var workspace = New();

        workspace.Members.Should().ContainSingle().Which.Should().BeEquivalentTo(new { UserId = _owner, Role = WorkspaceRole.Owner });
        workspace.OwnerUserId.Should().Be(_owner);
        workspace.DomainEvents.Should().ContainSingle(domainEvent => domainEvent is WorkspaceOpened)
            .And.ContainSingle(domainEvent => domainEvent is MemberAdded && ((MemberAdded)domainEvent).Role == WorkspaceRole.Owner);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Create__without_a_name__is_a_field_error(string name)
    {
        var created = Workspace.Create(WorkspaceId.New(), name, _owner, isPersonal: false, NewId(), _now);

        created.Error.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("name");
    }

    [Fact]
    public void Rename__trims__and_refuses_a_name_too_long()
    {
        var workspace = New();

        workspace.Rename("  Research  ").IsSuccess.Should().BeTrue();
        workspace.Name.Should().Be("Research");
        workspace.Rename(new string('n', Workspace.MaximumNameLength + 1)).IsFailure.Should().BeTrue();
        workspace.Name.Should().Be("Research");
    }

    [Fact]
    public void Remove__the_owner__is_refused_and_leaves_the_owner()
    {
        var workspace = New();

        var removed = workspace.Remove(_owner, _now);

        removed.Error.Code.Should().Be(WorkspaceErrorCodes.OwnerFixed);
        workspace.RoleOf(_owner).Should().Be(WorkspaceRole.Owner);
    }

    [Fact]
    public void Remove__a_member__ends_the_membership_and_says_so()
    {
        var workspace = WithMember(WorkspaceRole.Editor);

        workspace.Remove(_member, _now).IsSuccess.Should().BeTrue();

        workspace.RoleOf(_member).Should().BeNull();
        workspace.DomainEvents.OfType<MemberDropped>().Should().ContainSingle().Which.UserId.Should().Be(_member);
        workspace.Remove(_member, _now).Error.Code.Should().Be(WorkspaceErrorCodes.MemberNotFound);
    }

    [Fact]
    public void Transfer__makes_the_member_owner__and_the_previous_owner_admin()
    {
        var workspace = WithMember(WorkspaceRole.Editor);

        workspace.TransferTo(_member, _now).IsSuccess.Should().BeTrue();

        workspace.OwnerUserId.Should().Be(_member);
        workspace.RoleOf(_member).Should().Be(WorkspaceRole.Owner);
        workspace.RoleOf(_owner).Should().Be(WorkspaceRole.Admin);
        workspace.Members.Count(member => member.Role == WorkspaceRole.Owner).Should().Be(1);
        workspace.DomainEvents.OfType<MemberRoleSet>().Should().HaveCount(2);
    }

    [Fact]
    public void Transfer__to_a_non_member__or_of_a_personal_workspace__is_refused()
    {
        var workspace = New();
        var personal = New(isPersonal: true);
        personal.Add(NewId(), _member, WorkspaceRole.Admin, _now);

        workspace.TransferTo(_member, _now).Error.Code.Should().Be(WorkspaceErrorCodes.MemberNotFound);
        personal.TransferTo(_member, _now).Error.Code.Should().Be(WorkspaceErrorCodes.PersonalFixed);
        workspace.TransferTo(_owner, _now).IsSuccess.Should().BeTrue("handing it to its owner changes nothing");
        workspace.OwnerUserId.Should().Be(_owner);
    }

    [Fact]
    public void Add__a_member_twice__or_as_owner__is_refused()
    {
        var workspace = WithMember(WorkspaceRole.Viewer);

        workspace.Add(NewId(), _member, WorkspaceRole.Editor, _now).Error.Code.Should().Be(WorkspaceErrorCodes.AlreadyMember);
        workspace.Add(NewId(), UserId.New(), WorkspaceRole.Owner, _now).Error.Should().BeOfType<ValidationError>();
        workspace.RoleOf(_member).Should().Be(WorkspaceRole.Viewer);
    }

    [Fact]
    public void ChangeRole__changes_a_member__but_not_the_owner_nor_to_owner()
    {
        var workspace = WithMember(WorkspaceRole.Viewer);

        workspace.ChangeRole(_member, WorkspaceRole.Admin, _now).IsSuccess.Should().BeTrue();
        workspace.ChangeRole(_member, WorkspaceRole.Admin, _now).IsSuccess.Should().BeTrue();

        workspace.RoleOf(_member).Should().Be(WorkspaceRole.Admin);
        workspace.DomainEvents.OfType<MemberRoleSet>().Should().ContainSingle("an unchanged role raises nothing");
        workspace.ChangeRole(_owner, WorkspaceRole.Viewer, _now).Error.Code.Should().Be(WorkspaceErrorCodes.OwnerFixed);
        workspace.ChangeRole(_member, WorkspaceRole.Owner, _now).Error.Code.Should().Be(WorkspaceErrorCodes.OwnerFixed);
        workspace.ChangeRole(UserId.New(), WorkspaceRole.Viewer, _now).Error.Code.Should().Be(WorkspaceErrorCodes.MemberNotFound);
    }

    [Fact]
    public void Invitation__pending_then_accepted__adds_the_member_with_the_invited_role_once()
    {
        var workspace = New();
        var invitation = workspace.Invite(NewId(), "sam@example.com", WorkspaceRole.Viewer, "hash", _owner, _now, _week).Value;

        invitation.StatusName(_now).Should().Be("pending");
        workspace.RoleOf(_member).Should().BeNull("a pending invitation grants nothing");
        var accepted = workspace.Accept(invitation, _member, "sam@example.com", NewId(), _now.AddDays(1));

        accepted.Value.Role.Should().Be(WorkspaceRole.Viewer);
        workspace.RoleOf(_member).Should().Be(WorkspaceRole.Viewer);
        invitation.StatusName(_now).Should().Be("accepted");
        workspace.Accept(invitation, _member, "sam@example.com", NewId(), _now).Error.Code.Should().Be(WorkspaceErrorCodes.InvitationNotFound);
        workspace.Decline(invitation, "sam@example.com", _now).Error.Code.Should().Be(WorkspaceErrorCodes.InvitationNotFound);
    }

    [Fact]
    public void Invitation__declined_or_revoked__cannot_be_accepted()
    {
        var workspace = New();
        var declined = workspace.Invite(NewId(), "sam@example.com", WorkspaceRole.Editor, "one", _owner, _now, _week).Value;
        workspace.Decline(declined, "sam@example.com", _now).IsSuccess.Should().BeTrue();
        var revoked = workspace.Invite(NewId(), "sam@example.com", WorkspaceRole.Editor, "two", _owner, _now, _week).Value;
        workspace.Revoke(revoked.Id, _now).IsSuccess.Should().BeTrue();

        declined.StatusName(_now).Should().Be("declined");
        revoked.StatusName(_now).Should().Be("revoked");
        workspace.Accept(declined, _member, "sam@example.com", NewId(), _now).IsFailure.Should().BeTrue();
        workspace.Accept(revoked, _member, "sam@example.com", NewId(), _now).IsFailure.Should().BeTrue();
        workspace.Revoke(revoked.Id, _now).Error.Code.Should().Be(WorkspaceErrorCodes.InvitationNotFound);
        workspace.RoleOf(_member).Should().BeNull();
    }

    [Fact]
    public void Invitation__expired__cannot_be_accepted_or_declined_and_shows_as_expired()
    {
        var workspace = New();
        var invitation = workspace.Invite(NewId(), "sam@example.com", WorkspaceRole.Editor, "hash", _owner, _now, _week).Value;
        var later = _now + _week;

        workspace.Accept(invitation, _member, "sam@example.com", NewId(), later).Error.Code.Should().Be(WorkspaceErrorCodes.InvitationExpired);
        workspace.Decline(invitation, "sam@example.com", later).Error.Code.Should().Be(WorkspaceErrorCodes.InvitationExpired);
        invitation.StatusName(later).Should().Be("expired");
        workspace.RoleOf(_member).Should().BeNull();
    }

    [Fact]
    public void Invitation__for_another_address__is_refused()
    {
        var workspace = New();
        var invitation = workspace.Invite(NewId(), "sam@example.com", WorkspaceRole.Editor, "hash", _owner, _now, _week).Value;

        workspace.Accept(invitation, _member, "eve@example.com", NewId(), _now).Error.Code.Should().Be(WorkspaceErrorCodes.InvitationForAnother);
        invitation.StatusName(_now).Should().Be("pending");
    }

    [Fact]
    public void Invite__as_owner__is_refused__and_a_new_invitation_replaces_a_pending_one()
    {
        var workspace = New();

        workspace.Invite(NewId(), "sam@example.com", WorkspaceRole.Owner, "hash", _owner, _now, _week).Error.Should().BeOfType<ValidationError>();
        var first = workspace.Invite(NewId(), "sam@example.com", WorkspaceRole.Editor, "one", _owner, _now, _week).Value;
        var second = workspace.Invite(NewId(), "sam@example.com", WorkspaceRole.Admin, "two", _owner, _now, _week).Value;

        first.StatusName(_now).Should().Be("revoked");
        second.StatusName(_now).Should().Be("pending");
    }

    [Fact]
    public void Invitation__of_another_workspace__is_not_accepted_here()
    {
        var workspace = New();
        var other = New();
        var invitation = other.Invite(NewId(), "sam@example.com", WorkspaceRole.Editor, "hash", _owner, _now, _week).Value;

        workspace.Accept(invitation, _member, "sam@example.com", NewId(), _now).Error.Code.Should().Be(WorkspaceErrorCodes.InvitationNotFound);
    }

    [Fact]
    public void Accept__by_a_member__is_refused_and_keeps_the_invitation_open()
    {
        var workspace = WithMember(WorkspaceRole.Viewer);
        var invitation = workspace.Invite(NewId(), "sam@example.com", WorkspaceRole.Admin, "hash", _owner, _now, _week).Value;

        workspace.Accept(invitation, _member, "sam@example.com", NewId(), _now).Error.Code.Should().Be(WorkspaceErrorCodes.AlreadyMember);
        invitation.StatusName(_now).Should().Be("pending");
    }

    [Fact]
    public void Delete__a_personal_workspace__only_when_its_owner_has_another()
    {
        var personal = New(isPersonal: true);

        personal.Delete(ownerHasAnotherWorkspace: false, _now).Error.Code.Should().Be(WorkspaceErrorCodes.PersonalFixed);
        personal.DeletedAt.Should().BeNull();
        personal.Delete(ownerHasAnotherWorkspace: true, _now).IsSuccess.Should().BeTrue();
        personal.DeletedAt.Should().Be(_now);
    }

    [Fact]
    public void Delete__ends_every_membership_and_pending_invitation__and_says_so()
    {
        var workspace = WithMember(WorkspaceRole.Editor);
        var invitation = workspace.Invite(NewId(), "sam@example.com", WorkspaceRole.Editor, "hash", _owner, _now, _week).Value;

        workspace.Delete(ownerHasAnotherWorkspace: false, _now).IsSuccess.Should().BeTrue();

        workspace.Members.Should().BeEmpty();
        invitation.StatusName(_now).Should().Be("revoked");
        workspace.DomainEvents.OfType<MemberDropped>().Should().HaveCount(2);
        workspace.DomainEvents.OfType<WorkspaceClosed>().Should().ContainSingle();
    }

    private static Guid NewId() => new IdFactory(TimeProvider.System).NewGuid();

    private static Workspace New(bool isPersonal = false) =>
        Workspace.Create(WorkspaceId.New(), isPersonal ? "Personal" : "Team", _owner, isPersonal, NewId(), _now).Value;

    private static Workspace WithMember(WorkspaceRole role)
    {
        var workspace = New();
        workspace.Add(NewId(), _member, role, _now).IsSuccess.Should().BeTrue();
        workspace.TakeDomainEvents();
        return workspace;
    }
}
