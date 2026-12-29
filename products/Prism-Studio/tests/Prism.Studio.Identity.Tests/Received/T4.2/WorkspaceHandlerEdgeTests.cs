using PrismRag.Abstractions.Access;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// The workspace handlers as the endpoints call them (FR-ID-013 to FR-ID-016): what each refusal says to a member whose
/// role is too low and to someone who is not a member, what each change answers when it succeeds, and the order of the
/// lists of workspaces, members and invitations.
/// </summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class WorkspaceHandlerEdgeTests(PostgresFixture server) : IAsyncLifetime
{
    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 12, 21, 9, 0, 0, TimeSpan.Zero));
    private WorkspaceApi _api = null!;
    private UserId _owner;
    private UserId _viewer;
    private WorkspaceId _team;

    public async ValueTask InitializeAsync()
    {
        _api = await WorkspaceApi.StartAsync(server, _time);
        (_, _owner) = await _api.SignedInAsync("owner@example.com", "Owner");
        (_, _viewer) = await _api.SignedInAsync("viewer@example.com", "Zed Viewer");
        _team = (await _api.SendAsUserAsync(new CreateWorkspaceCommand(_owner, "Beta"))).Value.Id;
        await JoinAsync(_viewer, "viewer@example.com", "viewer");
    }

    public async ValueTask DisposeAsync() => await _api.DisposeAsync();

    [Fact]
    public async Task A_member_whose_role_is_too_low__is_told_what_it_does_not_allow()
    {
        var refusals = new Dictionary<string, Error>
        {
            ["rename it"] = (await _api.SendAsUserAsync(new RenameWorkspaceCommand(_viewer, _team, "Mine"))).Error,
            ["delete it"] = (await _api.SendAsUserAsync(new DeleteWorkspaceCommand(_viewer, _team))).Error,
            ["transfer it"] = (await _api.SendAsUserAsync(new TransferOwnershipCommand(_viewer, _team, _viewer))).Error,
            ["invite members"] = (await _api.SendAsUserAsync(new InviteMemberCommand(_viewer, _team, "new@example.com", null))).Error,
            ["revoke invitations"] = (await _api.SendAsUserAsync(new RevokeInvitationCommand(_viewer, _team, Guid.Empty))).Error,
            ["remove members"] = (await _api.SendAsUserAsync(new RemoveMemberCommand(_viewer, _team, _owner))).Error,
            ["change roles"] = (await _api.SendAsUserAsync(new ChangeMemberRoleCommand(_viewer, _team, _owner, "viewer"))).Error,
            ["change its security"] = (await _api.SendAsUserAsync(new SetWorkspaceMfaPolicyCommand(_viewer, _team, RequireMfa: false))).Error,
            ["see its invitations"] = (await _api.QueryAsUserAsync(new ListInvitationsQuery(_viewer, _team))).Error,
        };

        foreach (var (action, error) in refusals)
        {
            (error.Code, error.Message).Should().Be((WorkspaceErrorCodes.Forbidden, $"Your role in this workspace does not allow you to {action}."), action);
        }
    }

    [Fact]
    public async Task Someone_who_is_not_a_member__learns_only_that_there_is_no_such_workspace()
    {
        var (_, stranger) = await _api.SignedInAsync("stranger@example.com", "Stranger");

        var errors = new[]
        {
            (await _api.QueryAsUserAsync(new GetWorkspaceQuery(stranger, _team))).Error,
            (await _api.QueryAsUserAsync(new ListMembersQuery(stranger, _team))).Error,
            (await _api.SendAsUserAsync(new LeaveWorkspaceCommand(stranger, _team))).Error,
        };

        errors.Should().OnlyContain(error => error.Code == WorkspaceErrorCodes.NotFound && error.Message == "The workspace does not exist, or you are not a member of it.");
    }

    [Fact]
    public async Task Each_change__answers_true_when_it_is_made()
    {
        var (_, editor) = await _api.SignedInAsync("editor@example.com", "Editor");
        await JoinAsync(editor, "editor@example.com", "editor");
        var (_, extra) = await _api.SignedInAsync("extra@example.com", "Extra");
        await JoinAsync(extra, "extra@example.com", "viewer");
        var invitation = (await _api.SendAsUserAsync(new InviteMemberCommand(_owner, _team, "later@example.com", "editor"))).Value;
        var (_, declining) = await _api.SignedInAsync("declining@example.com", "Declining");
        await _api.SendAsUserAsync(new InviteMemberCommand(_owner, _team, "declining@example.com", null));
        var declineToken = _api.Email.LastToken;
        var other = (await _api.SendAsUserAsync(new CreateWorkspaceCommand(_owner, "Gamma"))).Value.Id;

        var changed = await _api.SendAsUserAsync(new ChangeMemberRoleCommand(_owner, _team, editor, "admin"));
        var revoked = await _api.SendAsUserAsync(new RevokeInvitationCommand(_owner, _team, invitation.Id));
        var declined = await _api.SendAsUserAsync(new DeclineInvitationCommand(declining, declineToken));
        var left = await _api.SendAsUserAsync(new LeaveWorkspaceCommand(_viewer, _team));
        var removed = await _api.SendAsUserAsync(new RemoveMemberCommand(_owner, _team, extra));
        var deleted = await _api.SendAsUserAsync(new DeleteWorkspaceCommand(_owner, other));
        var transferred = await _api.SendAsUserAsync(new TransferOwnershipCommand(_owner, _team, editor));

        new[] { changed, revoked, declined, left, removed, deleted, transferred }.Should().OnlyContain(result => result.IsSuccess && result.Value);
    }

    [Fact]
    public async Task A_role__that_is_owner_or_none__is_refused_in_words()
    {
        var owner = await _api.SendAsUserAsync(new ChangeMemberRoleCommand(_owner, _team, _viewer, "owner"));
        var none = await _api.SendAsUserAsync(new ChangeMemberRoleCommand(_owner, _team, _viewer, " "));
        var invite = await _api.SendAsUserAsync(new InviteMemberCommand(_owner, _team, "new@example.com", "owner"));

        foreach (var error in new[] { owner.Error, none.Error, invite.Error })
        {
            ((ValidationError)error).Errors.Should().ContainKey("role").WhoseValue.Should().Equal("The role is admin, editor or viewer.");
        }
    }

    [Fact]
    public async Task An_invitation_token__that_no_user_or_no_invitation_holds__opens_nothing()
    {
        await _api.SendAsUserAsync(new InviteMemberCommand(_owner, _team, "nobody@example.com", null));
        var token = _api.Email.LastToken;

        var unknownUser = await _api.SendAsUserAsync(new AcceptInvitationCommand(UserId.New(), token));
        var unknownToken = await _api.SendAsUserAsync(new DeclineInvitationCommand(_viewer, "not-a-token"));
        var noToken = await _api.SendAsUserAsync(new DeclineInvitationCommand(_viewer, " "));

        foreach (var error in new[] { unknownUser.Error, unknownToken.Error, noToken.Error })
        {
            (error.Code, error.Message).Should().Be((WorkspaceErrorCodes.InvitationNotFound, "The invitation is not valid any more."));
        }
    }

    [Fact]
    public async Task A_second_factor_of_ones_own_is_needed_to_require_one_in_a_team__and_a_personal_workspace_has_no_such_policy()
    {
        var personal = (await _api.App.Services.GetRequiredService<IMembershipLookup>().PersonalWorkspaceOfAsync(_owner, TestContext.Current.CancellationToken))!.Value;

        var team = await _api.SendAsUserAsync(new SetWorkspaceMfaPolicyCommand(_owner, _team, RequireMfa: true));
        var own = await _api.SendAsUserAsync(new SetWorkspaceMfaPolicyCommand(_owner, personal, RequireMfa: true));

        (team.Error.Code, team.Error.Message).Should().Be((WorkspaceErrorCodes.MfaEnrolFirst, "Set up a second factor of your own first, so that the requirement does not shut you out."));
        own.Error.Code.Should().Be(WorkspaceErrorCodes.PersonalFixed, "a personal workspace is refused for what it is, not for the owner's lack of a second factor");
    }

    [Fact]
    public async Task The_lists__put_the_personal_workspace_first_then_by_name__members_by_rank_then_name__and_invitations_newest_first()
    {
        await _api.SendAsUserAsync(new CreateWorkspaceCommand(_owner, "Alpha"));
        var (_, ann) = await _api.SignedInAsync("ann@example.com", "Ann Viewer");
        await JoinAsync(ann, "ann@example.com", "viewer");

        // The invitations sent while setting up share one instant, which the list orders by their random identifiers.
        _time.Advance(TimeSpan.FromMinutes(1));
        var first = (await _api.SendAsUserAsync(new InviteMemberCommand(_owner, _team, "first@example.com", null))).Value;
        _time.Advance(TimeSpan.FromMinutes(1));
        var second = (await _api.SendAsUserAsync(new InviteMemberCommand(_owner, _team, "second@example.com", null))).Value;

        var workspaces = (await _api.QueryAsUserAsync(new ListMyWorkspacesQuery(_owner))).Value;
        var members = (await _api.QueryAsUserAsync(new ListMembersQuery(_owner, _team))).Value;
        var invitations = (await _api.QueryAsUserAsync(new ListInvitationsQuery(_owner, _team))).Value;
        var shown = (await _api.QueryAsUserAsync(new GetWorkspaceQuery(_viewer, _team))).Value;

        workspaces.Select(workspace => (workspace.IsPersonal, workspace.Name)).Skip(1).Should().Equal((false, "Alpha"), (false, "Beta"));
        workspaces[0].IsPersonal.Should().BeTrue();
        members.Select(member => member.DisplayName).Should().Equal("Owner", "Ann Viewer", "Zed Viewer");
        invitations.Select(invitation => invitation.Id).Take(2).Should().Equal(second.Id, first.Id);
        shown.Should().BeEquivalentTo(new { Id = _team, Name = "Beta", Role = "viewer" });
    }

    private async Task JoinAsync(UserId user, string email, string role)
    {
        (await _api.SendAsUserAsync(new InviteMemberCommand(_owner, _team, email, role))).IsSuccess.Should().BeTrue();
        (await _api.SendAsUserAsync(new AcceptInvitationCommand(user, _api.Email.LastToken))).IsSuccess.Should().BeTrue();
    }
}
