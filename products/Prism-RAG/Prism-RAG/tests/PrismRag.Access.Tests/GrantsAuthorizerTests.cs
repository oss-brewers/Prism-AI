using System.Security.Claims;
using PrismRag.Abstractions.Access;
using PrismRag.Access.Application;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using static PrismRag.Access.Tests.AccessFakes;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Access.Tests;

/// <summary>One case per cell of the role matrix of product document 02, section 1.1, with the sharing rules of design document 07, section 3.1.</summary>
[Trait("Category", "Unit")]
public sealed class RoleMatrixTests
{
    private static readonly string _caller = TestSubjects.New();
    private static readonly string _other = TestSubjects.New();
    private static readonly TenantId _workspace = TenantId.New();

    public static TheoryData<Permission, WorkspaceRole, bool> WorkspaceLevel()
    {
        // Permission, role, allowed: the tenant-level rows of the matrix.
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
    public void Tenant_level__is_decided_by_role(Permission permission, WorkspaceRole role, bool allowed) =>
        RoleMatrix.Decide(permission, role, ResourceRef.ForWorkspace(_workspace), _caller).Should().Be(Allowed(allowed));

    [Theory]
    [MemberData(nameof(ResourceLevel))]
    public void Resource__is_decided_by_role_sharing_scope_and_ownership(Permission permission, WorkspaceRole role, SharingScope scope, bool owns, PermissionDecision decision) =>
        RoleMatrix.Decide(permission, role, new ResourceRef(_workspace, "dataset", "d1", owns ? _caller : _other, scope), _caller).Should().Be(decision);

    [Theory]
    [InlineData(Permission.ManageMembers, WorkspaceRole.Editor, PermissionDecision.DenyForbidden)]
    [InlineData(Permission.ManageIntegrations, WorkspaceRole.Admin, PermissionDecision.Allow)]
    public void Tenant_level_permission__on_a_resource__is_decided_as_for_the_tenant(Permission permission, WorkspaceRole role, PermissionDecision decision) =>
        RoleMatrix.Decide(permission, role, new ResourceRef(_workspace, "dataset", "d1", _caller, SharingScope.Workspace), _caller).Should().Be(decision);

    internal static PermissionDecision Allowed(bool allowed) => allowed ? PermissionDecision.Allow : PermissionDecision.DenyForbidden;
}

/// <summary>
/// The authoriser (L09, section 3; C3.4): the role the credential carries in its tenant, never a membership looked up; a
/// key's scopes and resource scope; the uploader's rule; grants to the user and to the groups the token names.
/// </summary>
[Trait("Category", "Unit")]
public sealed class GrantsAuthorizerTests
{
    private readonly string _user = TestSubjects.New();
    private readonly TenantId _workspace = TenantId.New();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task No_caller__is_denied_as_not_found__and_reads_nothing()
    {
        var authorizer = new GrantsAuthorizer(new Context(null, null, null), new Accessor(null), new Grants());

        (await authorizer.DecideAsync(Permission.Read, ResourceRef.ForWorkspace(_workspace), null, Cancellation)).Should().Be(PermissionDecision.DenyNotFound);
        authorizer.FilterReadable(new[] { new Item(TestSubjects.New(), SharingScope.Workspace) }.AsQueryable()).Should().BeEmpty();
    }

    [Fact]
    public async Task A_token_without_a_role__is_denied_as_not_found()
    {
        var authorizer = Authorizer(role: null);

        (await authorizer.DecideAsync(Permission.Read, ResourceRef.ForWorkspace(_workspace), null, Cancellation)).Should().Be(PermissionDecision.DenyNotFound);
    }

    [Fact]
    public async Task Another_tenant__does_not_exist_for_the_credential__whatever_its_role()
    {
        var authorizer = Authorizer(WorkspaceRole.Owner);

        (await authorizer.DecideAsync(Permission.Read, ResourceRef.ForWorkspace(TenantId.New()), null, Cancellation)).Should().Be(PermissionDecision.DenyNotFound);
        (await authorizer.DecideAsync(Permission.Read, new ResourceRef(TenantId.New(), "dataset", "d1", _user, SharingScope.Workspace), null, Cancellation)).Should().Be(PermissionDecision.DenyNotFound);
    }

    [Fact]
    public async Task Key_without_the_scope__is_denied__and_with_it_allowed()
    {
        var authorizer = Authorizer(WorkspaceRole.Editor, Key(_user, _workspace, WorkspaceRole.Editor, ["datasets:read"]));

        (await authorizer.DecideAsync(Permission.Edit, Shared(), "datasets:write", Cancellation)).Should().Be(PermissionDecision.DenyForbidden);
        (await authorizer.DecideAsync(Permission.Read, Shared(), "datasets:read", Cancellation)).Should().Be(PermissionDecision.Allow);
        (await authorizer.DecideAsync(Permission.Read, Shared(), null, Cancellation)).Should().Be(PermissionDecision.DenyForbidden, "a route without a key scope admits keys with admin only");
    }

    [Fact]
    public async Task A_write_scope__grants_the_read_of_its_area()
    {
        var authorizer = Authorizer(WorkspaceRole.Editor, Key(_user, _workspace, WorkspaceRole.Editor, ["datasets:write"]));

        (await authorizer.DecideAsync(Permission.Read, Shared(), "datasets:read", Cancellation)).Should().Be(PermissionDecision.Allow);
    }

    [Fact]
    public async Task Key_resource_scope__restricts_it_to_its_resources()
    {
        var authorizer = Authorizer(WorkspaceRole.Editor, Key(_user, _workspace, WorkspaceRole.Editor, ["datasets:read"], ["dataset:d1"]));

        (await authorizer.DecideAsync(Permission.Read, Shared("d1"), "datasets:read", Cancellation)).Should().Be(PermissionDecision.Allow);
        (await authorizer.DecideAsync(Permission.Read, Shared("d2"), "datasets:read", Cancellation)).Should().Be(PermissionDecision.DenyNotFound);
        (await authorizer.DecideAsync(Permission.Read, ResourceRef.ForWorkspace(_workspace), "datasets:read", Cancellation)).Should().Be(PermissionDecision.Allow, "the tenant itself is not a resource the scope limits");
    }

    [Fact]
    public async Task The_uploader__keeps_their_document__with_a_token_but_not_with_a_key()
    {
        var document = new ResourceRef(TenantId.New(), "document", "doc1", TestSubjects.New(), SharingScope.Private) { Uploader = _user };

        (await Authorizer(WorkspaceRole.Viewer).DecideAsync(Permission.Delete, document, null, Cancellation)).Should().Be(PermissionDecision.Allow);
        (await Authorizer(WorkspaceRole.Viewer).DecideAsync(Permission.ManageWorkspace, document, null, Cancellation)).Should().Be(PermissionDecision.DenyNotFound, "the rule gives nothing else");
        (await Authorizer(WorkspaceRole.Owner, Key(_user, _workspace, WorkspaceRole.Owner, ["admin"])).DecideAsync(Permission.Delete, document, null, Cancellation)).Should().Be(PermissionDecision.DenyNotFound);
    }

    [Fact]
    public async Task A_grant__finds_a_private_resource__and_allows_what_its_role_allows()
    {
        var resource = new ResourceRef(_workspace, "dataset", "d1", TestSubjects.New(), SharingScope.Private);
        var authorizer = Authorizer(WorkspaceRole.Viewer, grants: new Grants().To(_user, resource.GrantKey, WorkspaceRole.Editor));

        (await authorizer.DecideAsync(Permission.Read, resource, null, Cancellation)).Should().Be(PermissionDecision.Allow);
        (await authorizer.DecideAsync(Permission.Edit, resource, null, Cancellation)).Should().Be(PermissionDecision.Allow);
        (await authorizer.DecideAsync(Permission.Delete, resource, null, Cancellation)).Should().Be(PermissionDecision.DenyForbidden, "an editor grant does not delete");
    }

    [Fact]
    public async Task A_grant_to_a_group__reaches_a_caller_whose_token_names_the_group__and_no_one_else()
    {
        var group = IdFactory.System.NewGuid();
        var resource = new ResourceRef(_workspace, "dataset", "d1", TestSubjects.New(), SharingScope.Private);
        var grants = new Grants().ToGroup(group, resource.GrantKey, WorkspaceRole.Viewer);

        (await Authorizer(WorkspaceRole.Viewer, Token(_user, _workspace, WorkspaceRole.Viewer, group), grants).DecideAsync(Permission.Read, resource, null, Cancellation)).Should().Be(PermissionDecision.Allow);
        (await Authorizer(WorkspaceRole.Viewer, Token(_user, _workspace, WorkspaceRole.Viewer), grants).DecideAsync(Permission.Read, resource, null, Cancellation)).Should().Be(PermissionDecision.DenyNotFound);
    }

    [Fact]
    public async Task A_document__is_decided_by_the_grants_of_its_dataset()
    {
        var document = new ResourceRef(_workspace, "document", "doc1", TestSubjects.New(), SharingScope.Private) { GrantSource = new ResourceKey("dataset", "d1") };
        var authorizer = Authorizer(WorkspaceRole.Viewer, grants: new Grants().To(_user, new ResourceKey("dataset", "d1"), WorkspaceRole.Viewer));

        (await authorizer.DecideAsync(Permission.Read, document, null, Cancellation)).Should().Be(PermissionDecision.Allow);
    }

    [Fact]
    public async Task Ensure__answers_forbidden_or_not_found_with_their_codes()
    {
        var authorizer = Authorizer(WorkspaceRole.Viewer);

        (await authorizer.EnsureAsync(Permission.Edit, Shared(), Cancellation)).Error.Code.Should().Be(PermissionErrorCodes.Forbidden);
        (await authorizer.EnsureAsync(Permission.Read, new ResourceRef(_workspace, "dataset", "d1", TestSubjects.New(), SharingScope.Private), Cancellation)).Error.Code.Should().Be(PermissionErrorCodes.NotFound);
        (await authorizer.CanAsync(Permission.Read, Shared(), Cancellation)).Should().BeTrue();
    }

    [Fact]
    public async Task Lists__hold_own_private_every_shared__and_what_a_grant_names()
    {
        var mine = new Item(_user, SharingScope.Private);
        var shared = new Item(TestSubjects.New(), SharingScope.Workspace);
        var theirs = new Item(TestSubjects.New(), SharingScope.Private);
        var granted = new Item(TestSubjects.New(), SharingScope.Private);
        var items = new[] { mine, shared, theirs, granted };
        var authorizer = Authorizer(WorkspaceRole.Viewer, grants: new Grants().To(_user, new ResourceKey("item", "granted"), WorkspaceRole.Viewer));

        authorizer.FilterReadable(items.AsQueryable()).Should().BeEquivalentTo([mine, shared]);
        (await authorizer.FilterReadableAsync(items.AsQueryable(), "item", ids => item => ids.Contains("granted") && item == granted, Cancellation)).Should().BeEquivalentTo([mine, shared, granted]);
    }

    [Fact]
    public async Task The_caller__is_the_knowledge_principal_s_subject_with_its_groups__and_the_directory_passes_source_principals_through()
    {
        var context = new Context(_workspace, _user, WorkspaceRole.Editor, ["Sales", "Engineering Team", "Sales"]);
        var caller = new HttpPrincipalAccessor(context, context, new Accessor(Token(_user, _workspace, WorkspaceRole.Editor)));

        var access = await caller.CurrentAsync(Cancellation);

        access.Principals.Should().Equal(PrismRag.Abstractions.Search.DocumentAccess.User(_user), PrismRag.Abstractions.Search.DocumentAccess.Group("Engineering Team"), PrismRag.Abstractions.Search.DocumentAccess.Group("Sales"));
        access.Role.Should().Be(WorkspaceRole.Editor);
        caller.Current!.Tenant.Should().Be(_workspace);
        (await new IdentityDirectory().ResolveAsync(_workspace, ["a@example.com"], Cancellation)).Should().Equal("a@example.com");
    }

    private ResourceRef Shared(string id = "d1") => new(_workspace, "dataset", id, TestSubjects.New(), SharingScope.Workspace);

    private GrantsAuthorizer Authorizer(WorkspaceRole? role, ClaimsPrincipal? principal = null, Grants? grants = null) =>
        new(new Context(_workspace, _user, role), new Accessor(principal ?? Token(_user, _workspace, role)), grants ?? new Grants());
}
