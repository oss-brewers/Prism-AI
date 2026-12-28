using PrismRag.Abstractions.Access;
using PrismRag.Access.Application;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using static PrismRag.Access.Tests.AccessFakes;

namespace PrismRag.Access.Tests;

/// <summary>
/// The Access module decides as the platform's permission service did (C3.4): over every role, sharing scope, ownership and
/// grant of the fixture the security suite uses, the authoriser, reading the role from the credential and the groups from
/// the token, answers what the bridge of C1.1 answered from memberships and the group table. The expected decision is the
/// permission service's order, as <c>IdentityBridgeTests</c> recorded it: the role matrix, then a grant's role.
/// </summary>
[Trait("Category", "Unit")]
public sealed class AccessParityTests
{
    private static readonly string _user = TestSubjects.New();
    private static readonly TenantId _workspace = TenantId.New();
    private static readonly Guid _group = IdFactory.System.NewGuid();

    public static TheoryData<Permission, WorkspaceRole, SharingScope, bool, WorkspaceRole?, bool> Cells()
    {
        // Permission, role, sharing scope, the caller owns it, the role of a grant, whether the grant is to a group.
        var data = new TheoryData<Permission, WorkspaceRole, SharingScope, bool, WorkspaceRole?, bool>();
        foreach (var permission in new[] { Permission.Read, Permission.Create, Permission.Edit, Permission.Delete })
        {
            foreach (var role in Enum.GetValues<WorkspaceRole>())
            {
                foreach (var scope in new[] { SharingScope.Private, SharingScope.Workspace })
                {
                    foreach (var owns in new[] { true, false })
                    {
                        foreach (var granted in new WorkspaceRole?[] { null, WorkspaceRole.Viewer, WorkspaceRole.Editor, WorkspaceRole.Admin })
                        {
                            data.Add(permission, role, scope, owns, granted, false);
                            if (granted is not null)
                            {
                                data.Add(permission, role, scope, owns, granted, true);
                            }
                        }
                    }
                }
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cells))]
    public async Task The_authoriser__decides_as_the_permission_service_recorded(Permission permission, WorkspaceRole role, SharingScope scope, bool owns, WorkspaceRole? granted, bool toGroup)
    {
        var resource = new ResourceRef(_workspace, "dataset", "d1", owns ? _user : TestSubjects.New(), scope);
        var grants = new Grants();
        if (granted is { } held)
        {
            _ = toGroup ? grants.ToGroup(_group, resource.GrantKey, held) : grants.To(_user, resource.GrantKey, held);
        }

        var authorizer = new GrantsAuthorizer(new Context(_workspace, _user, role), new Accessor(Token(_user, _workspace, role, _group)), grants);

        (await authorizer.DecideAsync(permission, resource, null, TestContext.Current.CancellationToken)).Should().Be(Recorded(permission, role, scope, owns, granted));
    }

    // The permission service's decision for a member of the resource's workspace with a session (C1.1).
    private static PermissionDecision Recorded(Permission permission, WorkspaceRole role, SharingScope scope, bool owns, WorkspaceRole? granted)
    {
        PermissionDecision matrix;
        if (scope == SharingScope.Private && !owns)
        {
            matrix = PermissionDecision.DenyNotFound;
        }
        else
        {
            matrix = permission switch
            {
                Permission.Read => PermissionDecision.Allow,
                Permission.Create or Permission.Edit => RoleMatrixTests.Allowed(role >= WorkspaceRole.Editor),
                _ => RoleMatrixTests.Allowed((owns && role >= WorkspaceRole.Editor) || role >= WorkspaceRole.Admin),
            };
        }

        if (matrix == PermissionDecision.Allow || granted is not { } held)
        {
            return matrix;
        }

        var allows = permission switch
        {
            Permission.Read => true,
            Permission.Create or Permission.Edit => held >= WorkspaceRole.Editor,
            Permission.Delete => held >= WorkspaceRole.Admin,
            _ => false,
        };
        return allows ? PermissionDecision.Allow : PermissionDecision.DenyForbidden;
    }
}
