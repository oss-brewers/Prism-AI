using System.Security.Claims;
using Prism.Agents.Tenancy;
using Prism.Studio.Kernel;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Planes.InProcess.Tests;

/// <summary>T1.5: the role map names only what each component has, and covers what Studio uses.</summary>
public sealed class PermissionMapTests
{
    // Permissions of the components that Studio deliberately never asks for (L08, section 3.3).
    private static readonly string[] NeverUsed =
    [
        "runs.read_all_tenants",      // an operator's cross-tenant read: Studio's operator view goes through its own links
        "gateway.usage.read_all_tenants", // likewise; an operator's usage is summed per workspace (T11.3 may map it to the operator)
    ];

    [Fact]
    public void Every_permission_the_map_names_exists_in_its_component()
    {
        foreach (var component in PermissionMap.Components)
        {
            var own = ComponentPermissions.Of(component);
            foreach (var role in Enum.GetValues<WorkspaceRole>())
            {
                PermissionMap.For(role, component).Should().BeSubsetOf(own, $"{role} in {component}");
            }

            PermissionMap.ForApp(component).Should().BeSubsetOf(own);
            foreach (var reason in PermissionMap.SystemReasons)
            {
                PermissionMap.ForSystem(reason, component).Should().BeSubsetOf(own, $"{reason} in {component}");
            }
        }
    }

    [Fact]
    public void Every_permission_of_a_component_is_mapped_or_never_used()
    {
        foreach (var component in PermissionMap.Components)
        {
            var mapped = Enum.GetValues<WorkspaceRole>().SelectMany(r => PermissionMap.For(r, component))
                .Concat(PermissionMap.ForApp(component))
                .Concat(PermissionMap.SystemReasons.SelectMany(r => PermissionMap.ForSystem(r, component)))
                .ToHashSet();
            ComponentPermissions.Of(component).Except(mapped).Should().BeSubsetOf(NeverUsed, $"every permission of {component} is mapped or on the list");
        }
    }

    [Fact]
    public void A_higher_role_holds_everything_a_lower_one_does()
    {
        // Prism-RAG's map is one role of its own for each level (reader, editor, owner), which replaces the one below.
        foreach (var component in PermissionMap.Components.Where(c => c != PermissionMap.Rag))
        {
            PermissionMap.For(WorkspaceRole.Viewer, component).Should().BeSubsetOf(PermissionMap.For(WorkspaceRole.Builder, component));
            PermissionMap.For(WorkspaceRole.Builder, component).Should().BeSubsetOf(PermissionMap.For(WorkspaceRole.Admin, component));
            PermissionMap.For(WorkspaceRole.Admin, component).Should().BeSubsetOf(PermissionMap.For(WorkspaceRole.Owner, component));
        }
    }

    [Fact]
    public void The_table_of_L08_is_held()
    {
        PermissionMap.For(WorkspaceRole.Viewer, PermissionMap.Agents).Should().BeEquivalentTo(["runs.start", "runs.read", "runs.answer", "approvals.decide"]);
        PermissionMap.For(WorkspaceRole.Viewer, PermissionMap.Gateway).Should().BeEmpty();
        PermissionMap.For(WorkspaceRole.Builder, PermissionMap.Gateway).Should().Equal("gateway.usage.read");
        PermissionMap.For(WorkspaceRole.Owner, PermissionMap.Gateway).Should().Contain("gateway.tenants.export");
        PermissionMap.ForSystem("offboarding", PermissionMap.Workflow).Should().Equal("prism.workflow.erase-tenant");
        PermissionMap.For(WorkspaceRole.Builder).Should().Contain(["runs.cancel", "gateway.usage.read", "editor"]);
    }

    [Fact]
    public void An_unknown_component_or_reason_is_refused()
    {
        FluentActions.Invoking(() => PermissionMap.For(WorkspaceRole.Owner, "prism-nothing")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => PermissionMap.ForApp("prism-nothing")).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => PermissionMap.ForSystem("vacation", PermissionMap.Agents)).Should().Throw<ArgumentException>();
        FluentActions.Invoking(() => ComponentPermissions.Of("prism-nothing")).Should().Throw<ArgumentException>();
    }
}

/// <summary>T1.5, STU-SEC-2: a component accepts a call only for the workspace of its caller, and only for what it holds.</summary>
[Trait("Category", "Security")]
public sealed class AuthorizerTests
{
    private static ClaimsPrincipal Caller(string workspace, params string[] permissions) =>
        ComponentCallers.For(new Principal(new WorkspaceId(workspace), "user:1", PrincipalKind.User).WithPermissions(permissions), ComponentPermissions.Agents);

    [Fact]
    public async Task A_caller_of_another_workspace_is_refused_whatever_its_permissions()
    {
        var authorizer = new StudioAgentsAuthorizer();
        var caller = Caller("acme", "runs.start", "settings.write");
        (await authorizer.IsGrantedAsync(caller, new TenantId("acme"), "runs.start", null, CancellationToken.None)).Should().BeTrue();
        (await authorizer.IsGrantedAsync(caller, new TenantId("globex"), "runs.start", null, CancellationToken.None)).Should().BeFalse();
    }

    [Fact]
    public async Task A_permission_the_caller_does_not_hold_is_refused() =>
        (await new StudioAgentsAuthorizer().IsGrantedAsync(Caller("acme", "runs.start"), new TenantId("acme"), "settings.write", null, CancellationToken.None)).Should().BeFalse();

    [Fact]
    public async Task The_gateway_refuses_another_tenant_and_allows_a_call_across_tenants_only_to_a_system_caller()
    {
        var authorizer = new StudioGatewayAuthorizer();
        var admin = ComponentCallers.For(new Principal(new WorkspaceId("acme"), "user:1", PrincipalKind.User).WithPermissions(["gateway.settings.read"]), ComponentPermissions.Gateway);
        (await authorizer.IsGrantedAsync(admin, "acme", "gateway.settings.read", null, CancellationToken.None)).Should().BeTrue();
        (await authorizer.IsGrantedAsync(admin, "globex", "gateway.settings.read", null, CancellationToken.None)).Should().BeFalse();
        (await authorizer.IsGrantedAsync(admin, null, "gateway.settings.read", null, CancellationToken.None)).Should().BeFalse();
        var system = ComponentCallers.For(new Principal(new WorkspaceId("acme"), "system:offboarding", PrincipalKind.System).WithPermissions(["gateway.tenants.delete"]), ComponentPermissions.Gateway);
        (await authorizer.IsGrantedAsync(system, null, "gateway.tenants.delete", null, CancellationToken.None)).Should().BeTrue();
    }
}

/// <summary>T1.5, first cases of PlaneIdentityTests: a call made for a role carries that role's permissions in the component, and no more.</summary>
[Trait("Category", "Security")]
public sealed class PlaneIdentityTests
{
    private static Principal For(WorkspaceRole role) =>
        new Principal(new WorkspaceId("acme"), "user:1", PrincipalKind.User) { Groups = ["finance"] }.WithPermissions(PermissionMap.For(role));

    [Theory]
    [InlineData(WorkspaceRole.Viewer)]
    [InlineData(WorkspaceRole.Builder)]
    [InlineData(WorkspaceRole.Admin)]
    [InlineData(WorkspaceRole.Owner)]
    public void A_call_carries_the_roles_permissions_in_that_component_and_no_more(WorkspaceRole role)
    {
        foreach (var component in PermissionMap.Components)
        {
            var caller = ComponentCallers.For(For(role), component);
            caller.FindAll(ComponentCallers.PermissionClaim).Select(c => c.Value).Should().BeEquivalentTo(PermissionMap.For(role, component));
            caller.FindFirst(ComponentCallers.TenantClaim)!.Value.Should().Be("acme");
            caller.FindFirst("sub")!.Value.Should().Be("user:1");
            caller.Identity!.IsAuthenticated.Should().BeTrue();
        }
    }

    [Fact]
    public void A_workflow_caller_carries_its_permissions_as_its_component_reads_them_and_its_groups_as_roles()
    {
        var caller = ComponentCallers.For(For(WorkspaceRole.Admin), ComponentPermissions.Workflow);
        caller.FindAll("permission").Select(c => c.Value).Should().BeEquivalentTo(["prism.workflow.approve", "prism.workflow.erase"]);
        caller.IsInRole("finance").Should().BeTrue();
        caller.FindFirst(ComponentCallers.KindClaim)!.Value.Should().Be("user");
    }

    [Fact]
    public void A_principal_without_permissions_carries_none()
    {
        var caller = ComponentCallers.For(new Principal(new WorkspaceId("acme"), "app:1", PrincipalKind.App), ComponentPermissions.Agents);
        caller.FindAll(ComponentCallers.PermissionClaim).Should().BeEmpty();
        caller.FindFirst(ComponentCallers.KindClaim)!.Value.Should().Be("app");
    }
}
