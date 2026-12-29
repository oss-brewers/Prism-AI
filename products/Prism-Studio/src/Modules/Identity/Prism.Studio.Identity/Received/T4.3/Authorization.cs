using PrismRag.Abstractions.Access;
using System.Linq.Expressions;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Application;

/// <summary>
/// The role matrix of product document 02, section 1.1, with the sharing rules of design document 07, section 3.1,
/// as one table-driven decision. A private resource is invisible to everyone but its owner; workspace-level actions
/// are decided by role alone.
/// </summary>
internal static class RoleMatrix
{
    // The least role each workspace-level action needs.
    private static readonly Dictionary<Permission, WorkspaceRole> _workspaceLevel = new()
    {
        [Permission.Read] = WorkspaceRole.Viewer,
        [Permission.Create] = WorkspaceRole.Editor,
        [Permission.Edit] = WorkspaceRole.Admin,
        [Permission.Delete] = WorkspaceRole.Owner,
        [Permission.ManageIntegrations] = WorkspaceRole.Admin,
        [Permission.ManageMembers] = WorkspaceRole.Admin,
        [Permission.ViewUsage] = WorkspaceRole.Admin,
        [Permission.ManageWorkspace] = WorkspaceRole.Owner,
    };

    public static PermissionDecision Decide(Permission permission, WorkspaceRole role, ResourceRef resource, UserId caller)
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (resource.IsWorkspace || permission is Permission.ManageIntegrations or Permission.ManageMembers or Permission.ViewUsage or Permission.ManageWorkspace)
        {
            return Allowed(role.IsAtLeast(_workspaceLevel[permission]));
        }

        var owns = resource.Owner == caller;
        if ((resource.Scope ?? SharingScope.Workspace) == SharingScope.Private && !owns)
        {
            // Not-found over forbidden: a private resource of another member does not exist for the caller.
            return PermissionDecision.DenyNotFound;
        }

        return permission switch
        {
            Permission.Read => PermissionDecision.Allow,

            // Creating inside a resource (a document in a dataset) is editing it.
            Permission.Create or Permission.Edit => Allowed(role.IsAtLeast(WorkspaceRole.Editor)),

            // Deleting and changing the sharing scope: the resource's owner, if still an editor, or the workspace's owner and admins.
            _ => Allowed((owns && role.IsAtLeast(WorkspaceRole.Editor)) || role.IsAtLeast(WorkspaceRole.Admin)),
        };
    }

    private static PermissionDecision Allowed(bool allowed) => allowed ? PermissionDecision.Allow : PermissionDecision.DenyForbidden;
}

/// <summary>
/// The uploader's rule (FR-ID-022): the user who uploaded a document keeps read, update and delete on that document
/// after losing access to its dataset, by a change of its sharing or by leaving the workspace, and gains access to
/// nothing else. It applies to a signed-in user; a key acts in its workspace by the role matrix alone.
/// </summary>
internal static class DocumentUploaderAccessRule
{
    public static bool Allows(Permission permission, ResourceRef resource, UserId caller) =>
        resource.Uploader is { } uploader && uploader == caller && permission is Permission.Read or Permission.Edit or Permission.Delete;
}

/// <summary>Whether a user may act at all: an active account.</summary>
internal interface IPrincipalStatus
{
    Task<bool> IsActiveAsync(UserId user, CancellationToken cancellationToken);
}

/// <summary>Reads a user's status from the module's table.</summary>
internal sealed class PrincipalStatus(IdentityDbContext context) : IPrincipalStatus
{
    public async Task<bool> IsActiveAsync(UserId user, CancellationToken cancellationToken) =>
        await context.Users.AsNoTracking().AnyAsync(candidate => candidate.Id == user && candidate.Status == UserStatus.Active, cancellationToken).ConfigureAwait(false);
}

/// <summary>
/// The permission service of design document 07, section 3.1, in its order: an active principal; a member of the
/// resource's workspace (the one a key belongs to, for a key); the key's scope and resource scope; the role matrix
/// with the resource's sharing scope and owner; then, where the matrix refuses, the explicit grants on the resource to
/// the user or a group of theirs (FR-ID-024). An endpoint that names no key scope admits keys with <c>admin</c> only.
/// A workspace that asks more of its members, such as a second factor (FR-ID-005), refuses a member who lacks it.
/// </summary>
internal sealed class PermissionService(IWorkspaceContext workspace, IMembershipLookup memberships, IPrincipalStatus status, IHttpContextAccessor http, IWorkspaceAccessPolicy access, IGrantLookup grants) : IPermissionService
{
    public async ValueTask<PermissionDecision> DecideAsync(Permission permission, ResourceRef resource, string? scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resource);
        var principal = http.HttpContext?.User;
        if (workspace.User is not { } user || !await status.IsActiveAsync(user, cancellationToken).ConfigureAwait(false))
        {
            return workspace.User is null ? PermissionDecision.DenyNotFound : PermissionDecision.DenyForbidden;
        }

        var key = principal?.FindFirstValue(PrismRagClaimTypes.Credential) == CredentialKinds.ApiKey;
        if (!key && DocumentUploaderAccessRule.Allows(permission, resource, user))
        {
            return PermissionDecision.Allow;
        }

        if (key && principal!.FindFirstValue(PrismRagClaimTypes.Workspace) != resource.Workspace.ToString())
        {
            // A key belongs to one workspace; another's resources do not exist for it.
            return PermissionDecision.DenyNotFound;
        }

        var acting = workspace.Current == resource.Workspace && workspace.Role is not null;
        var role = acting
            ? workspace.Role
            : await memberships.RoleOfAsync(user, resource.Workspace, cancellationToken).ConfigureAwait(false);
        if (role is not { } held)
        {
            return PermissionDecision.DenyNotFound;
        }

        // Workspace resolution checked what the workspace of the request asks beyond membership; another workspace a
        // route names, such as /workspaces/{workspaceId}, is checked here (FR-ID-005).
        if (!acting && principal is not null && await access.CheckAsync(principal, user, resource.Workspace, cancellationToken).ConfigureAwait(false) is not null)
        {
            return PermissionDecision.DenyForbidden;
        }

        if (key)
        {
            var resources = principal!.FindAll(PrismRagClaimTypes.ResourceScope).Select(claim => claim.Value).ToList();
            if (!resource.IsWorkspace && resources.Count > 0 && !resources.Contains($"{resource.Kind}:{resource.Id}", StringComparer.Ordinal))
            {
                return PermissionDecision.DenyNotFound;
            }

            if (!Scopes.Grants(principal.FindAll(PrismRagClaimTypes.Scope).Select(claim => claim.Value), scope ?? Scopes.Admin))
            {
                return PermissionDecision.DenyForbidden;
            }
        }

        var decision = RoleMatrix.Decide(permission, held, resource, user);
        if (decision == PermissionDecision.Allow || resource.IsWorkspace || !GrantableResources.Takes(resource.GrantKey.Kind))
        {
            return decision;
        }

        // Grants come after ownership and sharing scope: they add what their role allows on the resource, and a resource
        // the matrix hides from the caller is found when a grant names them.
        var granted = await grants.RoleOnAsync(user, resource.Workspace, resource.GrantKey, cancellationToken).ConfigureAwait(false);
        return granted is not { } grantedRole ? decision
            : GrantMatrix.Allows(grantedRole, permission) ? PermissionDecision.Allow
            : PermissionDecision.DenyForbidden;
    }

    public async ValueTask<bool> CanAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken) =>
        await DecideAsync(permission, resource, scope: null, cancellationToken).ConfigureAwait(false) == PermissionDecision.Allow;

    public async ValueTask<Result> EnsureAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken) =>
        PermissionErrors.Of(await DecideAsync(permission, resource, scope: null, cancellationToken).ConfigureAwait(false));

    public IQueryable<T> FilterReadable<T>(IQueryable<T> source)
        where T : class, IShareable
    {
        ArgumentNullException.ThrowIfNull(source);
        if (workspace.User is not { } user)
        {
            return source.Where(_ => false);
        }

        return source.Where(resource => resource.SharingScope == SharingScope.Workspace || resource.OwnerUserId == user);
    }

    public async ValueTask<IQueryable<T>> FilterReadableAsync<T>(IQueryable<T> source, string kind, Func<IReadOnlyCollection<string>, Expression<Func<T, bool>>> granted, CancellationToken cancellationToken)
        where T : class, IShareable
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(granted);
        if (workspace.User is not { } user || workspace.Current is not { } current)
        {
            return FilterReadable(source);
        }

        var ids = await grants.GrantedIdsAsync(user, current, kind, cancellationToken).ConfigureAwait(false);
        if (ids.Count == 0)
        {
            return FilterReadable(source);
        }

        Expression<Func<T, bool>> readable = resource => resource.SharingScope == SharingScope.Workspace || resource.OwnerUserId == user;
        return source.Where(Predicates.OrElse(readable, granted(ids)));
    }
}

/// <summary>The errors of the decisions.</summary>
internal static class PermissionErrors
{
    public static Error Forbidden { get; } = Error.Forbidden(PermissionErrorCodes.Forbidden, "Your role, or your key's scope, does not allow this.");

    public static Error NotFound { get; } = Error.NotFound(PermissionErrorCodes.NotFound, "The resource does not exist, or you cannot see it.");

    public static Result Of(PermissionDecision decision) => decision switch
    {
        PermissionDecision.Allow => Result.Success(),
        PermissionDecision.DenyForbidden => Forbidden,
        _ => NotFound,
    };
}
