using PrismRag.Abstractions.Access;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Infrastructure;
using PrismRag.Infrastructure.Messaging;
using PrismRag.SharedKernel;
using PrismRag.Testing.Infrastructure;

namespace Prism.Studio.Identity.Tests;

[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class PersonalWorkspaceTests(PostgresFixture server)
{
    [Fact]
    public async Task Registration__gives_the_new_user_one_personal_workspace_owned_by_them()
    {
        await using var harness = await IdentityHarness.CreateAsync(server, ("Prism:Rag:Identity:Registration", "Open"));

        var registered = await harness.SendAsync(new RegisterUserCommand("priya@example.com", "a long enough passphrase", "Priya"));
        await harness.DeliverEventsAsync();
        var workspaces = await harness.QueryAsync(new ListMyWorkspacesQuery(registered.Value.Created!.Value));

        workspaces.Value.Should().ContainSingle().Which.Should().BeEquivalentTo(new { IsPersonal = true, Role = "owner", Name = PersonalWorkspaceProvisioner.DefaultName });
    }

    [Fact]
    public async Task Bootstrap__gives_the_administrator_a_personal_workspace_too()
    {
        await using var harness = await IdentityHarness.CreateAsync(server, ("Prism:Rag:Identity:BootstrapCode", "the-code"));
        await harness.Services.GetRequiredService<BootstrapCode>().StartAsync(TestContext.Current.CancellationToken);

        var admin = await harness.SendAsync(new BootstrapCommand("the-code", "admin@example.com", "a long enough passphrase", "Admin"));
        await harness.DeliverEventsAsync();

        (await harness.Services.GetRequiredService<IMembershipLookup>().PersonalWorkspaceOfAsync(admin.Value, TestContext.Current.CancellationToken)).Should().NotBeNull();
    }

    [Fact]
    public async Task Event__delivered_twice_or_for_a_user_who_has_one__creates_no_second_workspace()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var user = await harness.NewUserAsync("sam@example.com");
        await harness.DeliverEventsAsync();

        var again = new UserRegistered(user, "sam@example.com", "Sam", IsPlatformAdmin: false);
        await harness.WithScopeAsync(async services =>
        {
            var context = services.GetRequiredService<IdentityDbContext>();
            var handled = await services.GetRequiredService<PersonalWorkspaceProvisioner>().HandleAsync(again, new IntegrationEventContext("repeat", harness.Time.GetUtcNow(), null), TestContext.Current.CancellationToken);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            return handled;
        });

        (await harness.CountAsync($"SELECT count(*) FROM workspaces WHERE owner_user_id = '{user.Value}' AND is_personal")).Should().Be(1);
    }
}

[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class InvitationFlowTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Invite__emails_a_link_with_a_token__kept_only_as_its_hash()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();

        var invitation = await harness.SendAsync(new InviteMemberCommand(owner, workspace, "Sam@Example.com", null));

        invitation.Value.Should().BeEquivalentTo(new { Email = "sam@example.com", Role = "editor", Status = "pending", Link = (string?)null });
        var mail = harness.Email.Sent.Last();
        mail.To.Should().Be("sam@example.com");
        mail.Body.Should().Contain("accept-invitation?token=");
        (await harness.CountAsync($"SELECT count(*) FROM invitations WHERE token_hash = '{Tokens.Hash(harness.Email.LastToken)}'")).Should().Be(1);
        (await harness.CountAsync($"SELECT count(*) FROM invitations WHERE token_hash = '{harness.Email.LastToken}'")).Should().Be(0);
    }

    [Fact]
    public async Task Invite__without_email__hands_the_link_to_the_inviter()
    {
        await using var harness = await IdentityHarness.CreateAsync(server, ("Prism:Rag:Identity:PublicBaseUrl", "https://rag.example.com"));
        harness.Email.Configured = false;
        var (owner, workspace) = await harness.TeamAsync();

        var invitation = await harness.SendAsync(new InviteMemberCommand(owner, workspace, "sam@example.com", "viewer"));

        invitation.Value.Link.Should().StartWith("https://rag.example.com/accept-invitation?token=");
        harness.Email.Sent.Should().BeEmpty();
    }

    [Fact]
    public async Task Pending_invitation__grants_no_access__and_accepting_grants_the_invited_role()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();
        var sam = await harness.NewUserAsync("sam@example.com");
        await harness.SendAsync(new InviteMemberCommand(owner, workspace, "sam@example.com", "viewer"));
        var lookup = harness.Services.GetRequiredService<IMembershipLookup>();

        var before = await lookup.RoleOfAsync(sam, workspace, Cancellation);
        var accepted = await harness.SendAsync(new AcceptInvitationCommand(sam, harness.Email.LastToken));
        var after = await lookup.RoleOfAsync(sam, workspace, Cancellation);

        before.Should().BeNull();
        accepted.Value.Should().BeEquivalentTo(new { Id = workspace, Role = "viewer", IsPersonal = false });
        after.Should().Be(WorkspaceRole.Viewer, "acceptance evicted the cached refusal");
        (await harness.SendAsync(new AcceptInvitationCommand(sam, harness.Email.LastToken))).Error.Code.Should().Be(WorkspaceErrorCodes.InvitationNotFound);
    }

    [Fact]
    public async Task Accept__by_another_account__is_refused()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();
        var eve = await harness.NewUserAsync("eve@example.com");
        await harness.SendAsync(new InviteMemberCommand(owner, workspace, "sam@example.com", null));

        var accepted = await harness.SendAsync(new AcceptInvitationCommand(eve, harness.Email.LastToken));

        accepted.Error.Code.Should().Be(WorkspaceErrorCodes.InvitationForAnother);
        (await harness.Services.GetRequiredService<IMembershipLookup>().RoleOfAsync(eve, workspace, Cancellation)).Should().BeNull();
    }

    [Fact]
    public async Task Decline__closes_the_invitation()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();
        var sam = await harness.NewUserAsync("sam@example.com");
        await harness.SendAsync(new InviteMemberCommand(owner, workspace, "sam@example.com", null));
        var token = harness.Email.LastToken;

        (await harness.SendAsync(new DeclineInvitationCommand(sam, token))).IsSuccess.Should().BeTrue();

        (await harness.SendAsync(new AcceptInvitationCommand(sam, token))).Error.Code.Should().Be(WorkspaceErrorCodes.InvitationNotFound);
        (await harness.QueryAsync(new ListInvitationsQuery(owner, workspace))).Value.Should().ContainSingle().Which.Status.Should().Be("declined");
    }

    [Fact]
    public async Task Revoke__makes_the_link_useless()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();
        var sam = await harness.NewUserAsync("sam@example.com");
        var invitation = await harness.SendAsync(new InviteMemberCommand(owner, workspace, "sam@example.com", null));

        (await harness.SendAsync(new RevokeInvitationCommand(owner, workspace, invitation.Value.Id))).IsSuccess.Should().BeTrue();

        (await harness.SendAsync(new AcceptInvitationCommand(sam, harness.Email.LastToken))).Error.Code.Should().Be(WorkspaceErrorCodes.InvitationNotFound);
        (await harness.SendAsync(new RevokeInvitationCommand(owner, workspace, invitation.Value.Id))).Error.Code.Should().Be(WorkspaceErrorCodes.InvitationNotFound);
    }

    [Fact]
    public async Task Expired_invitation__cannot_be_accepted()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();
        var sam = await harness.NewUserAsync("sam@example.com");
        await harness.SendAsync(new InviteMemberCommand(owner, workspace, "sam@example.com", null));
        harness.Time.Advance(TimeSpan.FromDays(8));

        (await harness.SendAsync(new AcceptInvitationCommand(sam, harness.Email.LastToken))).Error.Code.Should().Be(WorkspaceErrorCodes.InvitationExpired);
        (await harness.QueryAsync(new ListInvitationsQuery(owner, workspace))).Value.Single().Status.Should().Be("expired");
    }

    [Fact]
    public async Task Invite__an_existing_member__is_refused()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();

        var invitation = await harness.SendAsync(new InviteMemberCommand(owner, workspace, "owner@example.com", null));

        invitation.Error.Code.Should().Be(WorkspaceErrorCodes.AlreadyMember);
    }

    [Theory]
    [InlineData("owner", null)]
    [InlineData("admin", null)]
    [InlineData("editor", WorkspaceErrorCodes.Forbidden)]
    [InlineData("viewer", WorkspaceErrorCodes.Forbidden)]
    [InlineData(null, WorkspaceErrorCodes.NotFound)]
    public async Task Invite__only_owners_and_admins_may__and_a_non_member_learns_nothing(string? role, string? refusal)
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();
        var caller = role == "owner" ? owner : await harness.NewUserAsync("caller@example.com");
        if (role is "admin" or "editor" or "viewer")
        {
            await harness.JoinAsync(owner, workspace, caller, "caller@example.com", role);
        }

        var invitation = await harness.SendAsync(new InviteMemberCommand(caller, workspace, "sam@example.com", null));

        if (refusal is null)
        {
            invitation.IsSuccess.Should().BeTrue();
        }
        else
        {
            invitation.Error.Code.Should().Be(refusal);
        }
    }

    [Theory]
    [InlineData("owner")]
    [InlineData("superuser")]
    public async Task Invite__with_a_role_that_cannot_be_granted__is_a_field_error(string role)
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();

        var invitation = await harness.SendAsync(new InviteMemberCommand(owner, workspace, "sam@example.com", role));

        invitation.Error.Should().BeOfType<ValidationError>().Which.Errors.Should().ContainKey("role");
    }

    [Fact]
    public async Task Registration__by_invitation_only__admits_the_invited_address_with_its_token()
    {
        await using var harness = await IdentityHarness.CreateAsync(server, ("Prism:Rag:Identity:Registration", "InvitationOnly"));
        var (owner, workspace) = await harness.TeamAsync();
        await harness.SendAsync(new InviteMemberCommand(owner, workspace, "sam@example.com", null));
        var token = harness.Email.LastToken;

        var stranger = await harness.SendAsync(new RegisterUserCommand("eve@example.com", "a long enough passphrase", "Eve", token));
        var withoutToken = await harness.SendAsync(new RegisterUserCommand("sam@example.com", "a long enough passphrase", "Sam"));
        var invited = await harness.SendAsync(new RegisterUserCommand("sam@example.com", "a long enough passphrase", "Sam", token));

        stranger.Error.Code.Should().Be(IdentityErrorCodes.RegistrationClosed);
        withoutToken.Error.Code.Should().Be(IdentityErrorCodes.RegistrationClosed);
        invited.Value.Created.Should().NotBeNull();
        (await harness.SendAsync(new AcceptInvitationCommand(invited.Value.Created!.Value, token))).IsSuccess.Should().BeTrue();
    }
}

[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class MembershipChangeTests(PostgresFixture server)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Remove_member__revokes_access_on_the_next_lookup__though_it_was_cached()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();
        var sam = await harness.NewUserAsync("sam@example.com");
        await harness.JoinAsync(owner, workspace, sam, "sam@example.com", "editor");
        var lookup = harness.Services.GetRequiredService<IMembershipLookup>();
        (await lookup.RoleOfAsync(sam, workspace, Cancellation)).Should().Be(WorkspaceRole.Editor);

        (await harness.SendAsync(new RemoveMemberCommand(owner, workspace, sam))).IsSuccess.Should().BeTrue();

        (await lookup.RoleOfAsync(sam, workspace, Cancellation)).Should().BeNull();
        (await harness.QueryAsync(new ListMembersQuery(sam, workspace))).Error.Code.Should().Be(WorkspaceErrorCodes.NotFound);
    }

    [Fact]
    public async Task Remove_member__on_another_host__revokes_access_there_too()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        await using var other = await IdentityHarness.ForDatabaseAsync(harness.Database);
        var listener = other.Services.GetServices<IHostedService>().OfType<MembershipChangeListener>().Single();
        await listener.StartAsync(Cancellation);
        await listener.Listening.WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
        var (owner, workspace) = await harness.TeamAsync();
        var sam = await harness.NewUserAsync("sam@example.com");
        await harness.JoinAsync(owner, workspace, sam, "sam@example.com", "editor");
        var lookup = other.Services.GetRequiredService<IMembershipLookup>();
        (await lookup.RoleOfAsync(sam, workspace, Cancellation)).Should().Be(WorkspaceRole.Editor);

        await harness.SendAsync(new RemoveMemberCommand(owner, workspace, sam));

        await Eventually.BecomesTrueAsync(async () => await lookup.RoleOfAsync(sam, workspace, Cancellation) is null, "the other host was notified of the removal", TimeSpan.FromSeconds(5), Cancellation);
        await listener.StopAsync(Cancellation);
    }

    [Fact]
    public async Task Cached_entry__expires_after_a_minute__without_any_change()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();
        var lookup = harness.Services.GetRequiredService<MembershipLookup>();

        await lookup.RoleOfAsync(owner, workspace, Cancellation);
        await lookup.RoleOfAsync(owner, workspace, Cancellation);
        var cachedReads = lookup.Reads;
        harness.Time.Advance(MembershipLookup.Lifetime);
        await lookup.RoleOfAsync(owner, workspace, Cancellation);

        cachedReads.Should().Be(1);
        lookup.Reads.Should().Be(2);
    }

    [Fact]
    public async Task Leave__ends_the_membership__but_the_owner_cannot_leave()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();
        var sam = await harness.NewUserAsync("sam@example.com");
        await harness.JoinAsync(owner, workspace, sam, "sam@example.com", "viewer");

        (await harness.SendAsync(new LeaveWorkspaceCommand(sam, workspace))).IsSuccess.Should().BeTrue();
        (await harness.SendAsync(new LeaveWorkspaceCommand(owner, workspace))).Error.Code.Should().Be(WorkspaceErrorCodes.OwnerFixed);

        (await harness.Services.GetRequiredService<IMembershipLookup>().RoleOfAsync(sam, workspace, Cancellation)).Should().BeNull();
        (await harness.QueryAsync(new ListMembersQuery(owner, workspace))).Value.Should().ContainSingle().Which.UserId.Should().Be(owner);
    }

    [Fact]
    public async Task Role_change__takes_effect_on_the_next_lookup()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();
        var sam = await harness.NewUserAsync("sam@example.com");
        await harness.JoinAsync(owner, workspace, sam, "sam@example.com", "viewer");
        var lookup = harness.Services.GetRequiredService<IMembershipLookup>();
        await lookup.RoleOfAsync(sam, workspace, Cancellation);

        (await harness.SendAsync(new ChangeMemberRoleCommand(owner, workspace, sam, "admin"))).IsSuccess.Should().BeTrue();

        (await lookup.RoleOfAsync(sam, workspace, Cancellation)).Should().Be(WorkspaceRole.Admin);
        (await harness.SendAsync(new ChangeMemberRoleCommand(sam, workspace, owner, "viewer"))).Error.Code.Should().Be(WorkspaceErrorCodes.OwnerFixed);
        (await harness.SendAsync(new ChangeMemberRoleCommand(owner, workspace, sam, ""))).Error.Should().BeOfType<ValidationError>();
    }

    [Fact]
    public async Task Editor__cannot_remove_members_or_change_roles()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();
        var sam = await harness.NewUserAsync("sam@example.com");
        await harness.JoinAsync(owner, workspace, sam, "sam@example.com", "editor");

        (await harness.SendAsync(new RemoveMemberCommand(sam, workspace, owner))).Error.Code.Should().Be(WorkspaceErrorCodes.Forbidden);
        (await harness.SendAsync(new ChangeMemberRoleCommand(sam, workspace, sam, "admin"))).Error.Code.Should().Be(WorkspaceErrorCodes.Forbidden);
        (await harness.SendAsync(new RenameWorkspaceCommand(sam, workspace, "Mine"))).Error.Code.Should().Be(WorkspaceErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Transfer__hands_the_workspace_over__and_the_previous_owner_may_then_leave()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();
        var sam = await harness.NewUserAsync("sam@example.com");
        await harness.JoinAsync(owner, workspace, sam, "sam@example.com", "editor");

        (await harness.SendAsync(new TransferOwnershipCommand(sam, workspace, sam))).Error.Code.Should().Be(WorkspaceErrorCodes.Forbidden);
        (await harness.SendAsync(new TransferOwnershipCommand(owner, workspace, sam))).IsSuccess.Should().BeTrue();

        (await harness.QueryAsync(new GetWorkspaceQuery(sam, workspace))).Value.Should().BeEquivalentTo(new { Role = "owner", OwnerUserId = sam });
        (await harness.SendAsync(new LeaveWorkspaceCommand(owner, workspace))).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Delete__shuts_every_member_out__and_asks_the_modules_to_remove_its_data()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();
        var sam = await harness.NewUserAsync("sam@example.com");
        await harness.JoinAsync(owner, workspace, sam, "sam@example.com", "admin");
        var lookup = harness.Services.GetRequiredService<IMembershipLookup>();
        await lookup.RoleOfAsync(sam, workspace, Cancellation);

        (await harness.SendAsync(new DeleteWorkspaceCommand(sam, workspace))).Error.Code.Should().Be(WorkspaceErrorCodes.Forbidden);
        (await harness.SendAsync(new DeleteWorkspaceCommand(owner, workspace))).IsSuccess.Should().BeTrue();

        (await lookup.RoleOfAsync(sam, workspace, Cancellation)).Should().BeNull();
        (await harness.QueryAsync(new ListMyWorkspacesQuery(owner))).Value.Should().NotContain(listed => listed.Id == workspace);
        (await harness.CountAsync($"SELECT count(*) FROM outbox_messages WHERE type = '{WorkspaceDeletionRequested.EventType}' AND workspace_id = '{workspace.Value}'")).Should().Be(1);
    }

    [Fact]
    public async Task Personal_workspace__cannot_be_deleted_while_it_is_the_only_one__nor_transferred()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var owner = await harness.NewUserAsync("owner@example.com");
        await harness.DeliverEventsAsync();
        var personal = (await harness.Services.GetRequiredService<IMembershipLookup>().PersonalWorkspaceOfAsync(owner, Cancellation))!.Value;

        (await harness.SendAsync(new DeleteWorkspaceCommand(owner, personal))).Error.Code.Should().Be(WorkspaceErrorCodes.PersonalFixed);
        (await harness.SendAsync(new TransferOwnershipCommand(owner, personal, owner))).Error.Code.Should().Be(WorkspaceErrorCodes.PersonalFixed);
        await harness.SendAsync(new CreateWorkspaceCommand(owner, "Team"));
        (await harness.SendAsync(new DeleteWorkspaceCommand(owner, personal))).IsSuccess.Should().BeTrue();

        (await harness.Services.GetRequiredService<IMembershipLookup>().PersonalWorkspaceOfAsync(owner, Cancellation)).Should().BeNull();
    }

    [Fact]
    public async Task Membership_events__are_published_in_the_workspace_they_concern()
    {
        await using var harness = await IdentityHarness.CreateAsync(server);
        var (owner, workspace) = await harness.TeamAsync();
        var sam = await harness.NewUserAsync("sam@example.com");
        await harness.JoinAsync(owner, workspace, sam, "sam@example.com", "viewer");
        await harness.SendAsync(new ChangeMemberRoleCommand(owner, workspace, sam, "editor"));
        await harness.SendAsync(new RemoveMemberCommand(owner, workspace, sam));

        var events = await harness.WithContextAsync(context => context.Set<OutboxMessage>().AsNoTracking()
            .Where(message => message.WorkspaceId == workspace).OrderBy(message => message.Sequence).Select(message => message.Type).ToListAsync(Cancellation));

        events.Should().Equal(WorkspaceCreated.EventType, MemberJoined.EventType, MemberJoined.EventType, MemberRoleChanged.EventType, MemberRemoved.EventType);
    }
}
