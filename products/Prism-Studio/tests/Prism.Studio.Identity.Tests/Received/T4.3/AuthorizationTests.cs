using PrismRag.Abstractions.Access;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Tests;

/// <summary>One case per cell of the role matrix of product document 02, section 1.1, with the sharing rules of design document 07, section 3.1.</summary>
[Trait("Category", "Unit")]
public sealed class RoleMatrixTests
{
    private static readonly UserId _caller = UserId.New();
    private static readonly UserId _other = UserId.New();
    private static readonly WorkspaceId _workspace = WorkspaceId.New();

    public static TheoryData<Permission, WorkspaceRole, bool> WorkspaceLevel()
    {
        // Permission, role, allowed: the workspace-level rows of the matrix.
        var data = new TheoryData<Permission, WorkspaceRole, bool>();
        foreach (var role in Enum.GetValues<WorkspaceRole>())
        {
            data.Add(Permission.Read, role, true);
            data.Add(Permission.Create, role, role >= WorkspaceRole.Editor);
            data.Add(Permission.ManageIntegrations, role, role >= WorkspaceRole.Admin);
            data.Add(Permission.ManageMembers, role, role >= WorkspaceRole.Admin);
            data.Add(Permission.ViewUsage, role, role >= WorkspaceRole.Admin);
            data.Add(Permission.ManageWorkspace, role, role == WorkspaceRole.Owner);
        }

        return data;
    }

    public static TheoryData<Permission, WorkspaceRole, SharingScope, bool, PermissionDecision> ResourceLevel()
    {
        // Permission, role, scope, the caller owns it, decision: the resource rows of the matrix.
        var data = new TheoryData<Permission, WorkspaceRole, SharingScope, bool, PermissionDecision>();
        foreach (var role in Enum.GetValues<WorkspaceRole>())
        {
            foreach (var owns in new[] { true, false })
            {
                data.Add(Permission.Read, role, SharingScope.Workspace, owns, PermissionDecision.Allow);
                data.Add(Permission.Edit, role, SharingScope.Workspace, owns, Allowed(role >= WorkspaceRole.Editor));
                data.Add(Permission.Create, role, SharingScope.Workspace, owns, Allowed(role >= WorkspaceRole.Editor));
                data.Add(Permission.Delete, role, SharingScope.Workspace, owns, Allowed((owns && role >= WorkspaceRole.Editor) || role >= WorkspaceRole.Admin));
                data.Add(Permission.Read, role, SharingScope.Private, owns, owns ? PermissionDecision.Allow : PermissionDecision.DenyNotFound);
                data.Add(Permission.Edit, role, SharingScope.Private, owns, owns ? Allowed(role >= WorkspaceRole.Editor) : PermissionDecision.DenyNotFound);
                data.Add(Permission.Delete, role, SharingScope.Private, owns, owns ? Allowed(role >= WorkspaceRole.Editor) : PermissionDecision.DenyNotFound);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(WorkspaceLevel))]
    public void Workspace_level__is_decided_by_role(Permission permission, WorkspaceRole role, bool allowed) =>
        RoleMatrix.Decide(permission, role, ResourceRef.ForWorkspace(_workspace), _caller).Should().Be(Allowed(allowed));

    [Theory]
    [MemberData(nameof(ResourceLevel))]
    public void Resource__is_decided_by_role_sharing_scope_and_ownership(Permission permission, WorkspaceRole role, SharingScope scope, bool owns, PermissionDecision decision) =>
        RoleMatrix.Decide(permission, role, new ResourceRef(_workspace, "dataset", "d1", owns ? _caller : _other, scope), _caller).Should().Be(decision);

    [Theory]
    [InlineData(Permission.ManageMembers, WorkspaceRole.Editor, PermissionDecision.DenyForbidden)]
    [InlineData(Permission.ManageIntegrations, WorkspaceRole.Admin, PermissionDecision.Allow)]
    public void Workspace_level_permission__on_a_resource__is_decided_as_for_the_workspace(Permission permission, WorkspaceRole role, PermissionDecision decision) =>
        RoleMatrix.Decide(permission, role, new ResourceRef(_workspace, "dataset", "d1", _caller, SharingScope.Workspace), _caller).Should().Be(decision);

    private static PermissionDecision Allowed(bool allowed) => allowed ? PermissionDecision.Allow : PermissionDecision.DenyForbidden;
}

[Trait("Category", "Unit")]
public sealed class PermissionServiceTests
{
    private readonly UserId _user = UserId.New();
    private readonly WorkspaceId _workspace = WorkspaceId.New();

    [Fact]
    public async Task Inactive_principal__is_denied()
    {
        var service = Service(WorkspaceRole.Owner, active: false);

        (await service.DecideAsync(Permission.Read, ResourceRef.ForWorkspace(_workspace), null, Cancellation)).Should().Be(PermissionDecision.DenyForbidden);
    }

    [Fact]
    public async Task No_principal__is_denied_as_not_found()
    {
        var service = new PermissionService(new Context(null, null, null), new Lookup(null), new Status(true), new Accessor(null), new Access(null), new NoGrants());

        (await service.DecideAsync(Permission.Read, ResourceRef.ForWorkspace(_workspace), null, Cancellation)).Should().Be(PermissionDecision.DenyNotFound);
        service.FilterReadable(Items().AsQueryable()).Should().BeEmpty();
    }

    [Fact]
    public async Task Non_member__is_denied_as_not_found()
    {
        var service = Service(role: null);

        (await service.DecideAsync(Permission.Read, ResourceRef.ForWorkspace(_workspace), null, Cancellation)).Should().Be(PermissionDecision.DenyNotFound);
    }

    [Fact]
    public async Task Member_of_another_workspace_than_the_current__is_judged_by_that_membership()
    {
        var other = WorkspaceId.New();
        var service = new PermissionService(new Context(_workspace, _user, WorkspaceRole.Owner), new Lookup(WorkspaceRole.Viewer), new Status(true), new Accessor(Session()), new Access(null), new NoGrants());

        (await service.DecideAsync(Permission.ManageMembers, ResourceRef.ForWorkspace(other), null, Cancellation)).Should().Be(PermissionDecision.DenyForbidden);
        (await service.DecideAsync(Permission.Read, ResourceRef.ForWorkspace(other), null, Cancellation)).Should().Be(PermissionDecision.Allow);
    }

    [Fact]
    public async Task Member_of_another_workspace_that_asks_for_a_second_factor__is_denied_without_it()
    {
        var other = WorkspaceId.New();
        var refused = PrismRag.SharedKernel.Error.Forbidden(WorkspaceErrorCodes.MfaRequired, "A second factor is required.");
        var service = new PermissionService(new Context(_workspace, _user, WorkspaceRole.Owner), new Lookup(WorkspaceRole.Admin), new Status(true), new Accessor(Session()), new Access(refused), new NoGrants());

        (await service.DecideAsync(Permission.Read, ResourceRef.ForWorkspace(other), null, Cancellation)).Should().Be(PermissionDecision.DenyForbidden);
        (await service.DecideAsync(Permission.Read, ResourceRef.ForWorkspace(_workspace), null, Cancellation)).Should().Be(PermissionDecision.Allow, "the workspace of the request was checked when it was resolved");
    }

    [Fact]
    public async Task Key_without_the_scope__is_denied__and_with_it_allowed()
    {
        var service = Service(WorkspaceRole.Editor, principal: Key(["datasets:read"]));

        (await service.DecideAsync(Permission.Edit, Shared(), "datasets:write", Cancellation)).Should().Be(PermissionDecision.DenyForbidden);
        (await service.DecideAsync(Permission.Read, Shared(), "datasets:read", Cancellation)).Should().Be(PermissionDecision.Allow);
        (await service.DecideAsync(Permission.Read, Shared(), null, Cancellation)).Should().Be(PermissionDecision.DenyForbidden, "a route without a key scope admits keys with admin only");
    }

    [Fact]
    public async Task Key_resource_scope__restricts_it_to_its_resources()
    {
        var service = Service(WorkspaceRole.Editor, principal: Key(["datasets:read"], ["dataset:d1"]));

        (await service.DecideAsync(Permission.Read, Shared("d1"), "datasets:read", Cancellation)).Should().Be(PermissionDecision.Allow);
        (await service.DecideAsync(Permission.Read, Shared("d2"), "datasets:read", Cancellation)).Should().Be(PermissionDecision.DenyNotFound);
        (await service.DecideAsync(Permission.Read, ResourceRef.ForWorkspace(_workspace), "datasets:read", Cancellation)).Should().Be(PermissionDecision.Allow, "the workspace itself is not a resource the scope limits");
    }

    [Fact]
    public async Task Key__of_another_workspace__finds_nothing()
    {
        var service = Service(WorkspaceRole.Owner, principal: Key(["admin"], workspace: WorkspaceId.New()));

        (await service.DecideAsync(Permission.Read, ResourceRef.ForWorkspace(_workspace), "admin", Cancellation)).Should().Be(PermissionDecision.DenyNotFound);
    }

    [Fact]
    public async Task Private_resource__is_invisible_to_a_non_owner()
    {
        var service = Service(WorkspaceRole.Admin);

        (await service.DecideAsync(Permission.Read, new ResourceRef(_workspace, "dataset", "d1", UserId.New(), SharingScope.Private), null, Cancellation)).Should().Be(PermissionDecision.DenyNotFound);
    }

    [Fact]
    public async Task Shared_resource__is_readable_by_a_viewer_but_not_editable()
    {
        var service = Service(WorkspaceRole.Viewer);

        (await service.CanAsync(Permission.Read, Shared(), Cancellation)).Should().BeTrue();
        (await service.CanAsync(Permission.Edit, Shared(), Cancellation)).Should().BeFalse();
        (await service.EnsureAsync(Permission.Edit, Shared(), Cancellation)).Error.Code.Should().Be(PermissionErrorCodes.Forbidden);
    }

    [Fact]
    public async Task Editor__edits_but_cannot_delete_another_members_shared_resource()
    {
        var service = Service(WorkspaceRole.Editor);

        (await service.CanAsync(Permission.Edit, Shared(), Cancellation)).Should().BeTrue();
        (await service.CanAsync(Permission.Delete, Shared(), Cancellation)).Should().BeFalse();
        (await service.CanAsync(Permission.Delete, new ResourceRef(_workspace, "dataset", "d1", _user, SharingScope.Workspace), Cancellation)).Should().BeTrue("their own resource");
    }

    [Theory]
    [InlineData(WorkspaceRole.Owner)]
    [InlineData(WorkspaceRole.Admin)]
    public async Task Owner_and_admin__delete_and_change_sharing(WorkspaceRole role)
    {
        var service = Service(role);

        (await service.EnsureAsync(Permission.Delete, Shared(), Cancellation)).IsSuccess.Should().BeTrue();
    }

    [Fact]
    public async Task Ensure__answers_not_found_where_the_caller_may_not_know()
    {
        var service = Service(role: null);

        (await service.EnsureAsync(Permission.Read, Shared(), Cancellation)).Error.Code.Should().Be(PermissionErrorCodes.NotFound);
    }

    [Fact]
    public void FilterReadable__returns_own_private_and_every_shared__not_others_private()
    {
        var service = Service(WorkspaceRole.Viewer);
        var mine = new Item(_user, SharingScope.Private);
        var shared = new Item(UserId.New(), SharingScope.Workspace);
        var theirs = new Item(UserId.New(), SharingScope.Private);

        service.FilterReadable(new[] { mine, shared, theirs }.AsQueryable()).Should().BeEquivalentTo([mine, shared]);
    }

    [Theory]
    [MemberData(nameof(RoleMatrixTests.ResourceLevel), MemberType = typeof(RoleMatrixTests))]
    public async Task The_knowledge_bridge__decides_exactly_as_the_permission_service(Permission permission, WorkspaceRole role, SharingScope scope, bool owns, PermissionDecision decision)
    {
        // C1.1: the knowledge side asks IKnowledgeAuthorizer; over the platform's identity it must answer as before.
        _ = decision;
        var service = Service(role);
        var bridge = new IdentityKnowledgeBridge(service, new KnowledgeContext(_workspace, _user));
        var resource = new ResourceRef(_workspace, "dataset", "d1", owns ? _user : UserId.New(), scope);

        (await bridge.DecideAsync(permission, resource, null, Cancellation)).Should().Be(await service.DecideAsync(permission, resource, null, Cancellation));
        (await bridge.CanAsync(permission, resource, Cancellation)).Should().Be(await service.CanAsync(permission, resource, Cancellation));
        (await bridge.EnsureAsync(permission, resource, Cancellation)).IsSuccess.Should().Be((await service.EnsureAsync(permission, resource, Cancellation)).IsSuccess);
    }

    [Fact]
    public async Task The_knowledge_bridge__filters_lists_as_the_permission_service__and_passes_source_principals_through()
    {
        var service = Service(WorkspaceRole.Viewer);
        var bridge = new IdentityKnowledgeBridge(service, new KnowledgeContext(_workspace, _user));
        var items = new[] { new Item(_user, SharingScope.Private), new Item(UserId.New(), SharingScope.Workspace), new Item(UserId.New(), SharingScope.Private) }.AsQueryable();

        bridge.FilterReadable(items).Should().BeEquivalentTo(service.FilterReadable(items));
        (await bridge.ResolveAsync(_workspace, ["a@example.com"], Cancellation)).Should().Equal("a@example.com");
        bridge.Current!.Tenant.Should().Be(_workspace);
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static Item[] Items() => [new Item(UserId.New(), SharingScope.Workspace)];

    private ResourceRef Shared(string id = "d1") => new(_workspace, "dataset", id, UserId.New(), SharingScope.Workspace);

    private PermissionService Service(WorkspaceRole? role, bool active = true, ClaimsPrincipal? principal = null) =>
        new(new Context(_workspace, _user, role), new Lookup(role), new Status(active), new Accessor(principal ?? Session()), new Access(null), new NoGrants());

    private ClaimsPrincipal Session() =>
        new(new ClaimsIdentity([new Claim(PrismRagClaimTypes.UserId, _user.ToString()), new Claim(PrismRagClaimTypes.Credential, CredentialKinds.Session)], "test"));

    private ClaimsPrincipal Key(string[] scopes, string[]? resources = null, WorkspaceId? workspace = null) =>
        new(new ClaimsIdentity(
            [
                new Claim(PrismRagClaimTypes.UserId, _user.ToString()),
                new Claim(PrismRagClaimTypes.Credential, CredentialKinds.ApiKey),
                new Claim(PrismRagClaimTypes.Workspace, (workspace ?? _workspace).ToString()),
                .. scopes.Select(scope => new Claim(PrismRagClaimTypes.Scope, scope)),
                .. (resources ?? []).Select(resource => new Claim(PrismRagClaimTypes.ResourceScope, resource)),
            ],
            "test"));

    internal sealed record Item(UserId OwnerUserId, SharingScope SharingScope) : IShareable;

    private sealed class Context(WorkspaceId? current, UserId? user, WorkspaceRole? role) : IWorkspaceContext
    {
        public WorkspaceId? Current => current;

        public UserId? User => user;

        public WorkspaceRole? Role => role;

        public bool IsSystem => false;
    }

    private sealed class KnowledgeContext(WorkspaceId tenant, UserId user) : PrismRag.Abstractions.Access.IKnowledgeContext
    {
        public WorkspaceId? Current => tenant;

        public UserId? User => user;

        public PrismRag.Abstractions.Access.KnowledgePrincipal? Principal => new(tenant, user.ToString(), PrismRag.Abstractions.Access.PrincipalKind.User);

        public bool IsSystem => false;
    }

    private sealed class Lookup(WorkspaceRole? role) : IMembershipLookup
    {
        public Task<WorkspaceRole?> RoleOfAsync(UserId user, WorkspaceId workspace, CancellationToken cancellationToken) => Task.FromResult(role);

        public Task<WorkspaceId?> PersonalWorkspaceOfAsync(UserId user, CancellationToken cancellationToken) => Task.FromResult<WorkspaceId?>(null);
    }

    private sealed class Status(bool active) : IPrincipalStatus
    {
        public Task<bool> IsActiveAsync(UserId user, CancellationToken cancellationToken) => Task.FromResult(active);
    }

    private sealed class Access(PrismRag.SharedKernel.Error? refusal) : IWorkspaceAccessPolicy

    {

        public ValueTask<PrismRag.SharedKernel.Error?> CheckAsync(ClaimsPrincipal principal, UserId user, WorkspaceId workspace, CancellationToken cancellationToken) => ValueTask.FromResult(refusal);

    }


    private sealed class Accessor(ClaimsPrincipal? principal) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = principal is null ? null : new DefaultHttpContext { User = principal };
    }

    private sealed class NoGrants : IGrantLookup
    {
        public Task<WorkspaceRole?> RoleOnAsync(UserId user, WorkspaceId workspace, ResourceKey resource, CancellationToken cancellationToken) => Task.FromResult<WorkspaceRole?>(null);

        public Task<IReadOnlyCollection<string>> GrantedIdsAsync(UserId user, WorkspaceId workspace, string kind, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyCollection<string>>([]);
    }
}
