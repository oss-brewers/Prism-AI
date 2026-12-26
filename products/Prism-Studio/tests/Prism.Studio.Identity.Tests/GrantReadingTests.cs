using PrismRag.Abstractions.Access;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Search;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// The grants and groups as the module reads them on PostgreSQL (FR-ID-024, FR-CON-011): the highest role a user holds on a
/// resource directly or through a group of theirs, the resources of a kind granted to them, the caller's principals for
/// document access, the users and groups a source's principals map to, and the grant service's own refusals. The routes are
/// <c>ResourceGrantTests</c>'s, in the security suite; these tests run with the module's own.
/// </summary>
[Trait("Category", "Component")]
[Collection(IdentityDatabaseCollection.Name)]
public sealed class GrantReadingTests(PostgresFixture server) : IAsyncLifetime
{
    private static readonly DateTimeOffset _now = new(2026, 12, 21, 9, 0, 0, TimeSpan.Zero);

    private readonly WorkspaceId _workspace = WorkspaceId.New();
    private readonly UserId _ada = UserId.New();
    private readonly UserId _bob = UserId.New();
    private readonly UserId _carl = UserId.New();
    private readonly Guid _engineering = new("00000000-0000-0000-0000-0000000000e1");
    private readonly Guid _ops = new("00000000-0000-0000-0000-0000000000e2");
    private readonly Guid _namesake = new("00000000-0000-0000-0000-0000000000e3");
    private readonly Guid _twinA = new("00000000-0000-0000-0000-0000000000f1");
    private readonly Guid _twinB = new("00000000-0000-0000-0000-0000000000f2");

    private IdentityHarness _harness = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _harness = await IdentityHarness.CreateAsync(server);
        await _harness.WithContextAsync(async context =>
        {
            context.Users.Add(User.CreateExternal(_ada, "ada@example.com", "Ada Lovelace", _now).Value);
            context.Users.Add(User.CreateExternal(_bob, "bob@example.com", null, _now).Value);
            var carl = User.CreateExternal(_carl, "carl@example.com", "Carl", _now).Value;
            carl.Disable();
            context.Users.Add(carl);
            context.Groups.Add(new Group(_engineering, "Engineering", "eng-01", _now));
            context.Groups.Add(new Group(_ops, "Ops_Team", null, _now));
            context.Groups.Add(new Group(_namesake, "eng-01", null, _now));
            context.Groups.Add(new Group(_twinB, "Twins", null, _now));
            context.Groups.Add(new Group(_twinA, "twins", null, _now));
            context.GroupMembers.Add(new GroupMember(_engineering, _ada));
            context.GroupMembers.Add(new GroupMember(_ops, _bob));
            await context.SaveChangesAsync(Cancellation);
            context.Workspaces.Add(Workspace.Create(_workspace, "Grants", _ada, isPersonal: false, IdFactory.System.NewGuid(), _now).Value);
            return await context.SaveChangesAsync(Cancellation);
        });
    }

    public async ValueTask DisposeAsync() => await _harness.DisposeAsync();

    [Fact]
    public async Task The_role_on_a_resource__is_the_highest_of_the_users_grants_and_those_of_their_groups__and_no_one_elses()
    {
        await GrantAsync(new ResourceKey("dataset", "d1"), GrantPrincipalKinds.User, _ada.Value, WorkspaceRole.Viewer);
        await GrantAsync(new ResourceKey("dataset", "d1"), GrantPrincipalKinds.Group, _engineering, WorkspaceRole.Editor);
        await GrantAsync(new ResourceKey("dataset", "d1"), GrantPrincipalKinds.User, _bob.Value, WorkspaceRole.Admin);
        await GrantAsync(new ResourceKey("dataset", "d2"), GrantPrincipalKinds.Group, _ops, WorkspaceRole.Admin);
        await GrantAsync(new ResourceKey("agent", "d1"), GrantPrincipalKinds.User, _ada.Value, WorkspaceRole.Admin);
        await GrantAsync(new ResourceKey("dataset", "d3"), GrantPrincipalKinds.User, _ada.Value, WorkspaceRole.Viewer);

        var (onFirst, onSecond, ofBob, granted, elsewhere) = await InScopeAsync(_workspace, async lookup => (
            await lookup.RoleOnAsync(_ada, _workspace, new ResourceKey("dataset", "d1"), Cancellation),
            await lookup.RoleOnAsync(_ada, _workspace, new ResourceKey("dataset", "d2"), Cancellation),
            await lookup.RoleOnAsync(_bob, _workspace, new ResourceKey("dataset", "d2"), Cancellation),
            await lookup.GrantedIdsAsync(_ada, _workspace, "dataset", Cancellation),
            await lookup.RoleOnAsync(_ada, WorkspaceId.New(), new ResourceKey("dataset", "d1"), Cancellation)));

        onFirst.Should().Be(WorkspaceRole.Editor, "the group's editor grant is above the user's viewer grant, and Bob's admin grant is his");
        onSecond.Should().BeNull("Ada is not in the group granted");
        ofBob.Should().Be(WorkspaceRole.Admin);
        granted.Should().BeEquivalentTo("d1", "d3");
        elsewhere.Should().BeNull("the grants read are those of the workspace asked about");
    }

    [Fact]
    public async Task The_callers_principals__are_their_user_and_their_groups__with_the_role_of_the_request()
    {
        await _harness.WithContextAsync(async context =>
        {
            context.GroupMembers.Add(new GroupMember(_twinB, _ada));
            context.GroupMembers.Add(new GroupMember(_twinA, _ada));
            return await context.SaveChangesAsync(Cancellation);
        });

        CallerAccess access;
        CallerAccess nobody;
        await using (var scope = _harness.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(_workspace, _ada, WorkspaceRole.Editor))
        {
            access = await scope.ServiceProvider.GetRequiredService<IAccessPrincipals>().CurrentAsync(Cancellation);
        }

        await using (var scope = _harness.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(_workspace))
        {
            nobody = await scope.ServiceProvider.GetRequiredService<IAccessPrincipals>().CurrentAsync(Cancellation);
        }

        access.Should().BeEquivalentTo(new CallerAccess(_ada, WorkspaceRole.Editor, [DocumentAccess.User(_ada), DocumentAccess.Group(_engineering), DocumentAccess.Group(_twinA), DocumentAccess.Group(_twinB)]), options => options.WithStrictOrdering());
        nobody.Should().Be(CallerAccess.Nobody);
    }

    [Fact]
    public async Task A_sources_principals__map_to_active_users_by_address__and_to_groups_by_provider_id_before_name()
    {
        var matches = await _harness.WithScopeAsync(services => services.GetRequiredService<IPrincipalDirectory>().FindAsync(
            [" ADA@example.com ", "carl@example.com", "", "nobody@example.com", "bob@example.com"],
            ["eng-01", "ops_team", "Ops%", "twins", "  ", "unknown"],
            Cancellation));

        matches.Users.Should().BeEquivalentTo(new Dictionary<string, UserId> { ["ada@example.com"] = _ada, ["bob@example.com"] = _bob });
        matches.Groups.Should().BeEquivalentTo(new Dictionary<string, Guid>
        {
            ["eng-01"] = _engineering,
            ["ops_team"] = _ops,
            ["twins"] = _twinA,
        });
    }

    [Fact]
    public async Task The_directory__needs_its_lists__and_matches_a_name_as_it_is()
    {
        var directory = _harness.Services.CreateScope().ServiceProvider.GetRequiredService<IPrincipalDirectory>();

        await FluentActions.Awaiting(() => directory.FindAsync(null!, [], Cancellation)).Should().ThrowAsync<ArgumentNullException>();
        await FluentActions.Awaiting(() => directory.FindAsync([], null!, Cancellation)).Should().ThrowAsync<ArgumentNullException>();
        PrincipalDirectory.Escape(@"a\b%c_d").Should().Be(@"a\\b\%c\_d");
    }

    [Fact]
    public async Task A_grant_to_a_group__is_listed_with_its_name__changed_by_granting_again__and_revoked_once()
    {
        var dataset = new ResourceKey("dataset", "g1");

        var (first, second, listed, revoked, again) = await AsCallerAsync(async service => (
            await service.GrantAsync(dataset, new ResourceGrantRequest(" group ", _engineering.ToString(), "viewer"), Cancellation),
            await service.GrantAsync(dataset, new ResourceGrantRequest("group", _engineering.ToString(), "editor"), Cancellation),
            await service.ListAsync(dataset, Cancellation),
            await service.RevokeAsync(dataset, (await service.ListAsync(dataset, Cancellation))[0].Id, Cancellation),
            await service.RevokeAsync(dataset, (await service.GrantAsync(dataset, new ResourceGrantRequest("group", _ops.ToString(), "admin"), Cancellation)).Value.Id, Cancellation)));

        first.Value.Should().BeEquivalentTo(new { ResourceKind = "dataset", ResourceId = "g1", PrincipalKind = "group", PrincipalId = _engineering.ToString(), PrincipalName = "Engineering", Role = "viewer" });
        second.Value.Id.Should().Be(first.Value.Id, "granting again changes the role of the grant there is");
        second.Value.Role.Should().Be("editor");
        listed.Should().ContainSingle().Which.Should().BeEquivalentTo(second.Value);
        revoked.IsSuccess.Should().BeTrue();
        again.IsSuccess.Should().BeTrue();
        (await AsCallerAsync(service => service.RevokeAsync(dataset, first.Value.Id, Cancellation))).Error.Code.Should().Be(GrantErrorCodes.NotFound);
        (await AsCallerAsync(service => service.ListAsync(dataset, Cancellation))).Should().BeEmpty();
    }

    [Fact]
    public async Task The_list__names_each_user_by_name_and_address__in_the_order_granted()
    {
        var agent = new ResourceKey("agent", "a1");
        await GrantAsync(agent, GrantPrincipalKinds.User, _ada.Value, WorkspaceRole.Viewer, _now);
        await GrantAsync(agent, GrantPrincipalKinds.User, _bob.Value, WorkspaceRole.Editor, _now.AddMinutes(1));

        var listed = await AsCallerAsync(service => service.ListAsync(agent, Cancellation));

        listed.Select(grant => (grant.PrincipalId, grant.PrincipalName, grant.Role)).Should().Equal((_ada.ToString(), "Ada Lovelace <ada@example.com>", "viewer"), (_bob.ToString(), "bob <bob@example.com>", "editor"));
    }

    [Fact]
    public async Task A_grant__is_refused_outside_a_workspace__for_a_role_it_cannot_give__and_for_a_principal_that_is_not_one()
    {
        var dataset = new ResourceKey("dataset", "r1");

        var outside = await _harness.WithScopeAsync(services => services.GetRequiredService<ResourceGrantService>().GrantAsync(dataset, new ResourceGrantRequest("group", _ops.ToString(), "viewer"), Cancellation));
        var member = await AsCallerAsync(service => service.GrantAsync(new ResourceKey("dataset", "m1"), new ResourceGrantRequest("user", _ada.Value.ToString(), "editor"), Cancellation));
        var (owner, unknownRole, robot, noGroup, notMember, notAUser) = await AsCallerAsync(async service => (
            await service.GrantAsync(dataset, new ResourceGrantRequest("group", _ops.ToString(), "owner"), Cancellation),
            await service.GrantAsync(dataset, new ResourceGrantRequest("group", _ops.ToString(), "chief"), Cancellation),
            await service.GrantAsync(dataset, new ResourceGrantRequest("robot", _ops.ToString(), "viewer"), Cancellation),
            await service.GrantAsync(dataset, new ResourceGrantRequest("group", Guid.Empty.ToString(), "viewer"), Cancellation),
            await service.GrantAsync(dataset, new ResourceGrantRequest("user", _bob.ToString(), "viewer"), Cancellation),
            await service.GrantAsync(dataset, new ResourceGrantRequest("user", "someone", "viewer"), Cancellation)));

        member.Value.Should().BeEquivalentTo(new { PrincipalKind = "user", PrincipalId = _ada.ToString(), PrincipalName = "Ada Lovelace <ada@example.com>", Role = "editor" }, "a member is named by the plain id as well as by the user id");
        outside.Error.Code.Should().Be(WorkspaceErrorCodes.Required);
        ((ValidationError)owner.Error).Errors.Keys.Should().Equal("role");
        ((ValidationError)unknownRole.Error).Errors.Keys.Should().Equal("role");
        ((ValidationError)robot.Error).Errors.Keys.Should().Equal("principalKind");
        noGroup.Error.Code.Should().Be(GrantErrorCodes.UnknownGroup);
        notMember.Error.Code.Should().Be(GrantErrorCodes.NotAMember);
        notAUser.Error.Code.Should().Be(GrantErrorCodes.NotAMember);
        (await AsCallerAsync(service => service.ListAsync(dataset, Cancellation))).Should().BeEmpty();
    }

    [Fact]
    public async Task The_groups_to_pick__are_those_whose_name_starts_with_the_text__with_its_wildcards_taken_as_they_are()
    {
        var (eng, ops, wildcard, all) = await AsCallerAsync(async service => (
            await service.GroupsAsync(" ENG", Cancellation),
            await service.GroupsAsync("Ops_", Cancellation),
            await service.GroupsAsync("%", Cancellation),
            await service.GroupsAsync(null, Cancellation)));

        // The order of names is the database's collation's, which differs between servers; only what is found is checked.
        eng.Select(group => group.Id).Should().BeEquivalentTo([_namesake, _engineering]);
        ops.Should().Equal(new GrantableGroupDto(_ops, "Ops_Team"));
        wildcard.Should().BeEmpty();
        all.Select(group => group.Id).Should().BeEquivalentTo([_engineering, _ops, _namesake, _twinA, _twinB]);
    }

    private async Task<int> GrantAsync(ResourceKey resource, string kind, Guid principal, WorkspaceRole role, DateTimeOffset? at = null)
    {
        using (WorkspaceScope.Begin(_workspace))
        {
            return await _harness.WithContextAsync(async context =>
            {
                context.ResourceGrants.Add(new ResourceGrant(IdFactory.System.NewGuid(), _workspace, resource, kind, principal, role, _ada, at ?? _now));
                return await context.SaveChangesAsync(Cancellation);
            });
        }
    }

    private async Task<T> InScopeAsync<T>(WorkspaceId workspace, Func<IGrantLookup, Task<T>> read)
    {
        await using var scope = _harness.Services.CreateAsyncScope();
        using (WorkspaceScope.Begin(workspace, _ada))
        {
            return await read(scope.ServiceProvider.GetRequiredService<IGrantLookup>());
        }
    }

    private async Task<T> AsCallerAsync<T>(Func<ResourceGrantService, Task<T>> work)
    {
        await using var scope = _harness.Services.CreateAsyncScope();
        using (WorkspaceScope.Begin(_workspace, _ada, WorkspaceRole.Admin))
        {
            return await work(scope.ServiceProvider.GetRequiredService<ResourceGrantService>());
        }
    }
}
