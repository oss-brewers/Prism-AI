using PrismRag.Abstractions.Access;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Prism.Studio.Identity.Application;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Tests;

/// <summary>
/// The permission service's reading of explicit grants (FR-ID-024; design document 07, section 3.1): after ownership and
/// sharing scope, a grant to the caller or a group of theirs adds what its role allows on that resource, a private resource
/// it names is found, nothing is taken away, a non-member gains nothing, and the workspace-level permissions are never
/// granted. The routes and the database are <c>ResourceGrantTests</c>'s, in the security suite.
/// </summary>
[Trait("Category", "Unit")]
public sealed class ResourceGrantDecisionTests
{
    private readonly UserId _user = UserId.New();
    private readonly WorkspaceId _workspace = WorkspaceId.New();
    private readonly Grants _grants = new();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public static TheoryData<WorkspaceRole, Permission, bool> Matrix()
    {
        var data = new TheoryData<WorkspaceRole, Permission, bool>();
        foreach (var role in GrantMatrix.Roles)
        {
            data.Add(role, Permission.Read, true);
            data.Add(role, Permission.Create, role >= WorkspaceRole.Editor);
            data.Add(role, Permission.Edit, role >= WorkspaceRole.Editor);
            data.Add(role, Permission.Delete, role >= WorkspaceRole.Admin);
            data.Add(role, Permission.ManageMembers, false);
            data.Add(role, Permission.ManageIntegrations, false);
            data.Add(role, Permission.ViewUsage, false);
            data.Add(role, Permission.ManageWorkspace, false);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Matrix))]
    public void The_role_of_a_grant__allows_its_actions_on_the_resource_only(WorkspaceRole role, Permission permission, bool allowed) =>
        GrantMatrix.Allows(role, permission).Should().Be(allowed);

    [Fact]
    public async Task A_private_resource_of_another_member__is_found_by_a_viewer_grant__and_read_but_not_changed()
    {
        var service = Service(WorkspaceRole.Viewer);
        var dataset = Private("d1");

        (await service.DecideAsync(Permission.Read, dataset, null, Cancellation)).Should().Be(PermissionDecision.DenyNotFound, "no grant yet");
        _grants.Add("dataset", "d1", WorkspaceRole.Viewer);

        (await service.DecideAsync(Permission.Read, dataset, null, Cancellation)).Should().Be(PermissionDecision.Allow);
        (await service.DecideAsync(Permission.Edit, dataset, null, Cancellation)).Should().Be(PermissionDecision.DenyForbidden, "the grant shows it, so the refusal is no longer not-found");
        (await service.DecideAsync(Permission.Delete, dataset, null, Cancellation)).Should().Be(PermissionDecision.DenyForbidden);
    }

    [Fact]
    public async Task A_grant__takes_precedence_over_the_sharing_scope__and_over_the_members_role()
    {
        var service = Service(WorkspaceRole.Viewer);
        var shared = new ResourceRef(_workspace, "dataset", "d2", UserId.New(), SharingScope.Workspace);

        (await service.DecideAsync(Permission.Edit, shared, null, Cancellation)).Should().Be(PermissionDecision.DenyForbidden, "a viewer reads a shared dataset only");
        _grants.Add("dataset", "d2", WorkspaceRole.Editor);
        (await service.DecideAsync(Permission.Edit, shared, null, Cancellation)).Should().Be(PermissionDecision.Allow);
        (await service.DecideAsync(Permission.Delete, shared, null, Cancellation)).Should().Be(PermissionDecision.DenyForbidden);
        _grants.Add("dataset", "d2", WorkspaceRole.Admin);
        (await service.DecideAsync(Permission.Delete, shared, null, Cancellation)).Should().Be(PermissionDecision.Allow, "an admin grant manages the resource's sharing and grants");
    }

    [Fact]
    public async Task A_revoked_grant__gives_nothing_any_more()
    {
        var service = Service(WorkspaceRole.Editor);
        var dataset = Private("d3");
        _grants.Add("dataset", "d3", WorkspaceRole.Editor);
        (await service.DecideAsync(Permission.Edit, dataset, null, Cancellation)).Should().Be(PermissionDecision.Allow);

        _grants.Clear();

        (await service.DecideAsync(Permission.Edit, dataset, null, Cancellation)).Should().Be(PermissionDecision.DenyNotFound);
    }

    [Fact]
    public async Task A_grant__never_takes_away__what_ownership_and_scope_allow()
    {
        var service = Service(WorkspaceRole.Owner);
        _grants.Add("dataset", "d4", WorkspaceRole.Viewer);

        (await service.DecideAsync(Permission.Delete, new ResourceRef(_workspace, "dataset", "d4", UserId.New(), SharingScope.Workspace), null, Cancellation)).Should().Be(PermissionDecision.Allow);
    }

    [Fact]
    public async Task A_grant__lets_in_no_one_who_is_not_a_member()
    {
        var service = Service(role: null);
        _grants.Add("dataset", "d5", WorkspaceRole.Admin);

        (await service.DecideAsync(Permission.Read, Private("d5"), null, Cancellation)).Should().Be(PermissionDecision.DenyNotFound);
    }

    [Fact]
    public async Task A_document__is_decided_by_the_grants_of_its_dataset()
    {
        var service = Service(WorkspaceRole.Viewer);
        _grants.Add("dataset", "d6", WorkspaceRole.Editor);
        var document = new ResourceRef(_workspace, "document", "doc1", UserId.New(), SharingScope.Private) { GrantSource = new ResourceKey("dataset", "d6") };

        (await service.DecideAsync(Permission.Edit, document, null, Cancellation)).Should().Be(PermissionDecision.Allow);
        document.GrantKey.Should().Be(new ResourceKey("dataset", "d6"));
        Private("d6").GrantKey.Should().Be(new ResourceKey("dataset", "d6"));
    }

    [Fact]
    public async Task A_kind_that_takes_no_grants_and_the_workspace_itself__are_decided_without_them()
    {
        var service = Service(WorkspaceRole.Viewer);
        _grants.Add("assistant", "a1", WorkspaceRole.Admin);
        _grants.Add("workspace", _workspace.Value.ToString(), WorkspaceRole.Admin);

        (await service.DecideAsync(Permission.Read, new ResourceRef(_workspace, "assistant", "a1", UserId.New(), SharingScope.Private), null, Cancellation)).Should().Be(PermissionDecision.DenyNotFound);
        (await service.DecideAsync(Permission.ManageMembers, ResourceRef.ForWorkspace(_workspace), null, Cancellation)).Should().Be(PermissionDecision.DenyForbidden);
        GrantableResources.Takes("assistant").Should().BeFalse();
        GrantableResources.All.Should().Equal("dataset", "agent", "pipeline", "memory", "search_app");
    }

    [Fact]
    public async Task A_key__holds_its_owners_grants__within_its_scope()
    {
        var service = Service(WorkspaceRole.Viewer, Key(["datasets:read"]));
        _grants.Add("dataset", "d7", WorkspaceRole.Editor);

        (await service.DecideAsync(Permission.Read, Private("d7"), "datasets:read", Cancellation)).Should().Be(PermissionDecision.Allow);
        (await service.DecideAsync(Permission.Edit, Private("d7"), "datasets:write", Cancellation)).Should().Be(PermissionDecision.DenyForbidden, "the key's scope comes first");
    }

    [Fact]
    public async Task A_list__holds_the_granted_resources_beside_the_callers_own_and_the_shared()
    {
        var service = Service(WorkspaceRole.Viewer);
        var mine = new Item("m", _user, SharingScope.Private);
        var shared = new Item("s", UserId.New(), SharingScope.Workspace);
        var granted = new Item("g", UserId.New(), SharingScope.Private);
        var theirs = new Item("t", UserId.New(), SharingScope.Private);
        var items = new[] { mine, shared, granted, theirs }.AsQueryable();

        (await service.FilterReadableAsync(items, "dataset", Test, Cancellation)).Should().BeEquivalentTo([mine, shared], "no grant yet: as FilterReadable");
        _grants.Add("dataset", "g", WorkspaceRole.Viewer);
        _grants.Add("agent", "t", WorkspaceRole.Viewer);

        (await service.FilterReadableAsync(items, "dataset", Test, Cancellation)).Should().BeEquivalentTo([mine, shared, granted], "a grant of another kind counts for its own kind only");
        (await new PermissionService(new Context(null, null, null), new Lookup(null), new Status(true), new Accessor(null), new Access(), _grants).FilterReadableAsync(items, "dataset", Test, Cancellation))
            .Should().BeEmpty("no one acts");

        static System.Linq.Expressions.Expression<Func<Item, bool>> Test(IReadOnlyCollection<string> ids) => item => ids.Contains(item.Id);
    }

    [Fact]
    public async Task A_list_outside_any_workspace__holds_no_granted_resource()
    {
        var granted = new Item("g", UserId.New(), SharingScope.Private);
        var shared = new Item("s", UserId.New(), SharingScope.Workspace);
        _grants.Add("dataset", "g", WorkspaceRole.Viewer);
        var service = new PermissionService(new Context(null, _user, null), new Lookup(null), new Status(true), new Accessor(Session()), new Access(), _grants);

        (await service.FilterReadableAsync(new[] { granted, shared }.AsQueryable(), "dataset", ids => item => ids.Contains(item.Id), Cancellation))
            .Should().Equal(shared);
    }

    private ResourceRef Private(string id) => new(_workspace, "dataset", id, UserId.New(), SharingScope.Private);

    private PermissionService Service(WorkspaceRole? role, ClaimsPrincipal? principal = null) =>
        new(new Context(_workspace, _user, role), new Lookup(role), new Status(true), new Accessor(principal ?? Session()), new Access(), _grants);

    private ClaimsPrincipal Session() =>
        new(new ClaimsIdentity([new Claim(PrismRagClaimTypes.UserId, _user.ToString()), new Claim(PrismRagClaimTypes.Credential, CredentialKinds.Session)], "test"));

    private ClaimsPrincipal Key(string[] scopes) =>
        new(new ClaimsIdentity(
            [
                new Claim(PrismRagClaimTypes.UserId, _user.ToString()),
                new Claim(PrismRagClaimTypes.Credential, CredentialKinds.ApiKey),
                new Claim(PrismRagClaimTypes.Workspace, _workspace.ToString()),
                .. scopes.Select(scope => new Claim(PrismRagClaimTypes.Scope, scope)),
            ],
            "test"));

    internal sealed record Item(string Id, UserId OwnerUserId, SharingScope SharingScope) : IShareable;

    // The grants the caller holds, directly or through a group: the highest role per resource counts.
    private sealed class Grants : IGrantLookup
    {
        private readonly List<(string Kind, string Id, WorkspaceRole Role)> _held = [];

        public void Add(string kind, string id, WorkspaceRole role) => _held.Add((kind, id, role));

        public void Clear() => _held.Clear();

        public Task<WorkspaceRole?> RoleOnAsync(UserId user, WorkspaceId workspace, ResourceKey resource, CancellationToken cancellationToken) =>
            Task.FromResult(_held.Where(grant => grant.Kind == resource.Kind && grant.Id == resource.Id).Select(grant => (WorkspaceRole?)grant.Role).Max());

        public Task<IReadOnlyCollection<string>> GrantedIdsAsync(UserId user, WorkspaceId workspace, string kind, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyCollection<string>>([.. _held.Where(grant => grant.Kind == kind).Select(grant => grant.Id)]);
    }

    private sealed class Context(WorkspaceId? current, UserId? user, WorkspaceRole? role) : IWorkspaceContext
    {
        public WorkspaceId? Current => current;

        public UserId? User => user;

        public WorkspaceRole? Role => role;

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

    private sealed class Access : IWorkspaceAccessPolicy
    {
        public ValueTask<Error?> CheckAsync(ClaimsPrincipal principal, UserId user, WorkspaceId workspace, CancellationToken cancellationToken) => ValueTask.FromResult<Error?>(null);
    }

    private sealed class Accessor(ClaimsPrincipal? principal) : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get; set; } = principal is null ? null : new DefaultHttpContext { User = principal };
    }
}
