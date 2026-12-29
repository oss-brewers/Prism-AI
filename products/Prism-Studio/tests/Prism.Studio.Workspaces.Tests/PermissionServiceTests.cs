using Prism.Studio.Kernel;

namespace Prism.Studio.Workspaces.Tests;

/// <summary>T4.3: the role matrix of L08, section 3.2, and the check of section 3.1: the role, then ownership, then sharing, then the strongest grant
/// on the resource or its parent.</summary>
public sealed class PermissionServiceTests
{
    private static readonly Guid Ana = Guid.Parse("00000000-0000-0000-0000-0000000000a1");
    private static readonly Guid Ben = Guid.Parse("00000000-0000-0000-0000-0000000000b2");
    private static readonly IReadOnlyDictionary<(string Kind, string Id), GrantRole> NoGrants = new Dictionary<(string, string), GrantRole>();

    private static readonly ResourceRef Solution = new(ResourceKinds.Solution, "s1");
    private static readonly ResourceRef App = new(ResourceKinds.App, "a1") { Owner = Ben, Parent = Solution };

    // L08, section 3.2, row by row: the lowest role that holds each permission (at least on its own resources); null for none.
    public static TheoryData<Permission, WorkspaceRole> Matrix => new()
    {
        { Permission.Read, WorkspaceRole.Viewer },
        { Permission.UseApps, WorkspaceRole.Viewer },
        { Permission.DecideAssigned, WorkspaceRole.Viewer },
        { Permission.Create, WorkspaceRole.Builder },
        { Permission.Edit, WorkspaceRole.Builder },
        { Permission.Delete, WorkspaceRole.Builder },
        { Permission.RunTests, WorkspaceRole.Builder },
        { Permission.Publish, WorkspaceRole.Builder },
        { Permission.SetLive, WorkspaceRole.Builder },
        { Permission.ReadRuns, WorkspaceRole.Builder },
        { Permission.ReadRunContent, WorkspaceRole.Builder },
        { Permission.EditAny, WorkspaceRole.Admin },
        { Permission.ReadAllRuns, WorkspaceRole.Admin },
        { Permission.ControlRuns, WorkspaceRole.Admin },
        { Permission.DecideAny, WorkspaceRole.Admin },
        { Permission.ManageCatalogue, WorkspaceRole.Admin },
        { Permission.ManagePolicy, WorkspaceRole.Admin },
        { Permission.ManageMembers, WorkspaceRole.Admin },
        { Permission.ManageKeys, WorkspaceRole.Admin },
        { Permission.ViewUsage, WorkspaceRole.Admin },
        { Permission.ReadAudit, WorkspaceRole.Admin },
        { Permission.Grant, WorkspaceRole.Admin },
        { Permission.DeleteWorkspace, WorkspaceRole.Owner },
        { Permission.TransferOwnership, WorkspaceRole.Owner },
    };

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Each_permission_is_held_from_its_role_in_the_matrix_upwards(Permission permission, WorkspaceRole lowest)
    {
        foreach (var role in Enum.GetValues<WorkspaceRole>())
        {
            RolePermissions.Of(role).Contains(permission).Should().Be(role >= lowest, $"{role} and {permission}");
        }
    }

    [Fact]
    public void The_matrix_names_every_permission()
    {
        Matrix.Select(row => row.Data.Item1).Should().BeEquivalentTo(Enum.GetValues<Permission>());
    }

    [Fact]
    public void A_grant_gives_its_role_and_those_below_on_its_resource()
    {
        RolePermissions.Of(GrantRole.Reader).Should().BeEquivalentTo([Permission.Read, Permission.UseApps]);
        RolePermissions.Of(GrantRole.Editor).Should().BeEquivalentTo([Permission.Read, Permission.UseApps, Permission.Edit, Permission.RunTests, Permission.Publish]);
        RolePermissions.Of(GrantRole.Owner).Should().BeEquivalentTo(
            [Permission.Read, Permission.UseApps, Permission.Edit, Permission.RunTests, Permission.Publish, Permission.Delete, Permission.SetLive, Permission.Grant]);
        RolePermissions.TryParse("editor", out var editor).Should().BeTrue();
        editor.Should().Be(GrantRole.Editor);
        RolePermissions.TryParse("admin", out _).Should().BeFalse();
        GrantRole.Owner.ToWireName().Should().Be("owner");
    }

    [Fact]
    public void A_builder_holds_their_own_work_workspace_wide_only_to_create_and_an_administrator_holds_everyones()
    {
        RolePermissions.HoldsWorkspaceWide(WorkspaceRole.Builder, Permission.Create).Should().BeTrue("creating is workspace-wide");
        PermissionRules.Allows(WorkspaceRole.Builder, Ana, Permission.Create, null, NoGrants).Should().BeTrue();
        PermissionRules.Allows(WorkspaceRole.Builder, Ana, Permission.Edit, null, NoGrants).Should().BeFalse();
        PermissionRules.Allows(WorkspaceRole.Builder, Ana, Permission.Edit, App, NoGrants).Should().BeFalse("the app is Ben's");
        PermissionRules.Allows(WorkspaceRole.Admin, Ana, Permission.Edit, App, NoGrants).Should().BeTrue("an administrator edits anyone's");
        PermissionRules.Allows(WorkspaceRole.Viewer, Ana, Permission.Create, null, NoGrants).Should().BeFalse();
    }

    [Fact]
    public void The_owner_of_a_resource_does_what_an_owner_may_on_it_but_not_what_the_role_keeps()
    {
        PermissionRules.Allows(WorkspaceRole.Builder, Ben, Permission.Edit, App, NoGrants).Should().BeTrue();
        PermissionRules.Allows(WorkspaceRole.Builder, Ben, Permission.SetLive, App, NoGrants).Should().BeTrue();
        PermissionRules.Allows(WorkspaceRole.Builder, Ben, Permission.ReadRuns, App, NoGrants).Should().BeTrue();
        PermissionRules.Allows(WorkspaceRole.Builder, Ben, Permission.ReadAllRuns, App, NoGrants).Should().BeFalse();
        PermissionRules.Allows(WorkspaceRole.Builder, Ben, Permission.ManageKeys, App, NoGrants).Should().BeFalse();
        PermissionRules.Allows(WorkspaceRole.Viewer, Ben, Permission.Edit, App, NoGrants).Should().BeFalse("a viewer who once owned it no longer builds");
    }

    [Fact]
    public void What_is_shared_with_the_workspace_every_member_reads_and_uses_and_nothing_more()
    {
        var shared = App with { Owner = null, Sharing = SharingScope.Workspace };
        PermissionRules.Allows(WorkspaceRole.Viewer, Ana, Permission.Read, shared, NoGrants).Should().BeTrue();
        PermissionRules.Allows(WorkspaceRole.Viewer, Ana, Permission.UseApps, shared, NoGrants).Should().BeTrue();
        PermissionRules.Allows(WorkspaceRole.Viewer, Ana, Permission.Edit, shared, NoGrants).Should().BeFalse();
        PermissionRules.Allows(WorkspaceRole.Viewer, Ana, Permission.Read, App, NoGrants).Should().BeFalse("a private resource needs a grant");
        PermissionRules.Allows(null, Ana, Permission.Read, shared, NoGrants).Should().BeFalse("one who is no member reads nothing");
    }

    [Fact]
    public void A_grant_on_the_resource_or_its_parent_gives_its_role_there_and_the_strongest_counts()
    {
        var onApp = new Dictionary<(string, string), GrantRole> { [(ResourceKinds.App, "a1")] = GrantRole.Reader };
        PermissionRules.Allows(WorkspaceRole.Viewer, Ana, Permission.UseApps, App, onApp).Should().BeTrue();
        PermissionRules.Allows(WorkspaceRole.Viewer, Ana, Permission.Edit, App, onApp).Should().BeFalse();

        var onSolution = new Dictionary<(string, string), GrantRole> { [(ResourceKinds.App, "a1")] = GrantRole.Reader, [(ResourceKinds.Solution, "s1")] = GrantRole.Editor };
        PermissionRules.Allows(WorkspaceRole.Viewer, Ana, Permission.Edit, App, onSolution).Should().BeTrue("the solution's grant reaches its app");
        PermissionRules.Allows(WorkspaceRole.Viewer, Ana, Permission.SetLive, App, onSolution).Should().BeFalse("an editor does not make a version live");
        PermissionRules.Allows(WorkspaceRole.Viewer, Ana, Permission.Edit, new ResourceRef(ResourceKinds.App, "a2"), onSolution).Should().BeFalse();
        PermissionRules.Allows(WorkspaceRole.Viewer, Ana, Permission.Grant, Solution, new Dictionary<(string, string), GrantRole> { [(ResourceKinds.Solution, "s1")] = GrantRole.Owner })
            .Should().BeTrue("an owner of a resource grants it to others");
    }

    [Fact]
    public void The_workspace_wide_check_on_the_context_is_a_persons_never_a_keys_or_an_embed_tokens()
    {
        var acme = new WorkspaceId("acme");
        var context = new WorkspaceContext();
        using (WorkspaceContext.Begin(new Principal(acme, "user:" + Ana, PrincipalKind.User), WorkspaceRole.Admin))
        {
            context.Holds(Permission.ManageKeys).Should().BeTrue();
            context.Holds(Permission.DeleteWorkspace).Should().BeFalse();
            context.Holds(Permission.Edit).Should().BeTrue("an administrator edits anyone's");
        }

        using (WorkspaceContext.Begin(new Principal(acme, "user:" + Ana, PrincipalKind.User), WorkspaceRole.Builder))
        {
            context.Holds(Permission.Create).Should().BeTrue();
            context.Holds(Permission.Publish).Should().BeFalse("a builder publishes their own only");
            context.HoldsOnOwn(Permission.Publish).Should().BeTrue();
        }

        using (WorkspaceContext.Begin(new Principal(acme, "key:k1", PrincipalKind.Service), WorkspaceRole.Owner))
        {
            context.Holds(Permission.ManageKeys).Should().BeFalse();
            context.HoldsOnOwn(Permission.Publish).Should().BeFalse();
        }

        using (WorkspaceContext.Begin(new Principal(acme, "embed:e1", PrincipalKind.Service), WorkspaceRole.Owner))
        {
            context.Holds(Permission.Read).Should().BeFalse();
        }

        context.Holds(Permission.Read).Should().BeFalse("outside every scope there is no one");
    }
}
