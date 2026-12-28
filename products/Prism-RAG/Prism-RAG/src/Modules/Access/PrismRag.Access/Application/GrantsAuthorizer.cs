using System.Linq.Expressions;
using System.Security.Claims;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Search;
using PrismRag.Access.Contracts;
using PrismRag.Access.Domain;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Access.Application;

/// <summary>
/// The role matrix of the platform (product document 02, section 1.1, with the sharing rules of design document 07, section
/// 3.1), as one table-driven decision: a private resource is invisible to everyone but its owner; tenant-level actions are
/// decided by role alone. Taken from the platform's Identity module (C3.4), so that the Access module decides as it did.
/// </summary>
internal static class RoleMatrix
{
    // The least role each tenant-level action needs.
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

    public static PermissionDecision Decide(Permission permission, WorkspaceRole role, ResourceRef resource, string caller)
    {
        ArgumentNullException.ThrowIfNull(resource);
        if (resource.IsWorkspace || permission is Permission.ManageIntegrations or Permission.ManageMembers or Permission.ViewUsage or Permission.ManageWorkspace)
        {
            return Allowed(role.IsAtLeast(_workspaceLevel[permission]));
        }

        var owns = string.Equals(resource.Owner, caller, StringComparison.Ordinal);
        if ((resource.Scope ?? SharingScope.Workspace) == SharingScope.Private && !owns)
        {
            // Not-found over forbidden: a private resource of another caller does not exist for this one.
            return PermissionDecision.DenyNotFound;
        }

        return permission switch
        {
            Permission.Read => PermissionDecision.Allow,

            // Creating inside a resource (a document in a dataset) is editing it.
            Permission.Create or Permission.Edit => Allowed(role.IsAtLeast(WorkspaceRole.Editor)),

            // Deleting and changing the sharing scope: the resource's owner, if still an editor, or the tenant's owners and admins.
            _ => Allowed((owns && role.IsAtLeast(WorkspaceRole.Editor)) || role.IsAtLeast(WorkspaceRole.Admin)),
        };
    }

    private static PermissionDecision Allowed(bool allowed) => allowed ? PermissionDecision.Allow : PermissionDecision.DenyForbidden;
}

/// <summary>
/// The uploader's rule (FR-ID-022): the user who uploaded a document keeps read, update and delete on that document after
/// losing access to its dataset, and gains access to nothing else. It applies to a user's token; a key acts by the role
/// matrix alone.
/// </summary>
internal static class DocumentUploaderAccessRule
{
    public static bool Allows(Permission permission, ResourceRef resource, string caller) =>
        resource.Uploader is { } uploader && string.Equals(uploader, caller, StringComparison.Ordinal) && permission is Permission.Read or Permission.Edit or Permission.Delete;
}

/// <summary>
/// The knowledge side's authoriser, caller and principals (L09, sections 1 and 3; work package C3.4), in the order of the
/// platform's permission service: a caller with a user; the tenant of the credential (a key's tenant, a token's); the key's
/// scopes and resource scope; the role matrix with the resource's sharing scope and owner, the role being the one the
/// credential carries in its tenant; then, where the matrix refuses, the grants on the resource to the user or a group the
/// token names. A resource of another tenant does not exist for the caller. An endpoint that names no key scope admits keys
/// with <c>admin</c> only.
/// </summary>
internal sealed class GrantsAuthorizer(IWorkspaceContext workspace, IHttpContextAccessor http, IGrantLookup grants) : IKnowledgeAuthorizer
{

    /// <inheritdoc />
    public async ValueTask<PermissionDecision> DecideAsync(Permission permission, ResourceRef resource, string? scope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(resource);
        var principal = http.HttpContext?.User;
        if (workspace.User is not { } user)
        {
            return PermissionDecision.DenyNotFound;
        }

        var key = principal?.FindFirstValue(PrismRagClaimTypes.Credential) == CredentialKinds.ApiKey;
        if (!key && DocumentUploaderAccessRule.Allows(permission, resource, user))
        {
            return PermissionDecision.Allow;
        }

        // The credential acts in its tenant alone; another tenant's resources do not exist for it.
        if (workspace.Current != resource.Workspace || workspace.Role is not { } role)
        {
            return PermissionDecision.DenyNotFound;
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

        var decision = RoleMatrix.Decide(permission, role, resource, user);
        if (decision == PermissionDecision.Allow || resource.IsWorkspace || !GrantableResources.Takes(resource.GrantKey.Kind))
        {
            return decision;
        }

        // Grants come after ownership and sharing scope: they add what their role allows on the resource, and a resource
        // the matrix hides from the caller is found when a grant names them.
        var granted = await grants.RoleOnAsync(user, CallerClaims.Groups(http.HttpContext?.User), resource.Workspace, resource.GrantKey, cancellationToken).ConfigureAwait(false);
        return granted is not { } grantedRole ? decision
            : GrantMatrix.Allows(grantedRole, permission) ? PermissionDecision.Allow
            : PermissionDecision.DenyForbidden;
    }

    /// <inheritdoc />
    public async ValueTask<bool> CanAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken) =>
        await DecideAsync(permission, resource, scope: null, cancellationToken).ConfigureAwait(false) == PermissionDecision.Allow;

    /// <inheritdoc />
    public async ValueTask<Result> EnsureAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken) =>
        AccessErrors.Of(await DecideAsync(permission, resource, scope: null, cancellationToken).ConfigureAwait(false));

    /// <inheritdoc />
    public IQueryable<T> FilterReadable<T>(IQueryable<T> source)
        where T : class, IShareable
    {
        ArgumentNullException.ThrowIfNull(source);
        if (workspace.User is not { } user)
        {
            return source.Where(_ => false);
        }

        return source.Where(resource => resource.SharingScope == SharingScope.Workspace || resource.OwnerSubject == user);
    }

    /// <inheritdoc />
    public async ValueTask<IQueryable<T>> FilterReadableAsync<T>(IQueryable<T> source, string kind, Func<IReadOnlyCollection<string>, Expression<Func<T, bool>>> granted, CancellationToken cancellationToken)
        where T : class, IShareable
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(granted);

        // A key limited to resources reads only those it names, in a list as on a single resource (DecideAsync).
        var keyScope = KeyScope(kind);
        if (keyScope is not null)
        {
            source = source.Where(granted(keyScope));
        }

        if (workspace.User is not { } user || workspace.Current is not { } current)
        {
            return FilterReadable(source);
        }

        var ids = await grants.GrantedIdsAsync(user, CallerClaims.Groups(http.HttpContext?.User), current, kind, cancellationToken).ConfigureAwait(false);
        if (ids.Count == 0)
        {
            return FilterReadable(source);
        }

        Expression<Func<T, bool>> readable = resource => resource.SharingScope == SharingScope.Workspace || resource.OwnerSubject == user;
        return source.Where(Predicates.OrElse(readable, granted(ids)));
    }

    // The ids of a kind that a key's resource scope names, or null when the caller is no key limited to resources.
    private List<string>? KeyScope(string kind)
    {
        var principal = http.HttpContext?.User;
        if (principal?.FindFirstValue(PrismRagClaimTypes.Credential) != CredentialKinds.ApiKey)
        {
            return null;
        }

        var resources = principal.FindAll(PrismRagClaimTypes.ResourceScope).Select(claim => claim.Value).ToList();
        var prefix = kind + ":";
        return resources.Count == 0 ? null : [.. resources.Where(resource => resource.StartsWith(prefix, StringComparison.Ordinal)).Select(resource => resource[prefix.Length..])];
    }
}

/// <summary>What the caller's claims say beyond the tenant, the user and the role.</summary>
internal static class CallerClaims
{
    /// <summary>The groups the caller's token names, as it names them.</summary>
    public static IReadOnlyList<string> Groups(ClaimsPrincipal? principal) =>
        [.. (principal?.FindAll(PrismRagClaimTypes.Group) ?? []).Select(claim => claim.Value).Distinct(StringComparer.Ordinal)];
}

/// <summary>
/// The caller as the knowledge side sees it (L09, section 1): the principal of the current work, and for document access
/// lists the user and the groups their token names, with the role the credential carries in its tenant.
/// </summary>
internal sealed class HttpPrincipalAccessor(IWorkspaceContext workspace, IKnowledgeContext knowledge, IHttpContextAccessor http) : IPrincipalAccessor, IAccessPrincipals
{
    private CallerAccess? _current;

    /// <inheritdoc />
    public KnowledgePrincipal? Current => knowledge.Principal;

    /// <inheritdoc />
    public Task<CallerAccess> CurrentAsync(CancellationToken cancellationToken)
    {
        // Every access filter matches the knowledge principal's access principals (C6.3): its subject and the groups its
        // credential names, whatever path the request takes. Outside a principal's scope, the workspace's user and the
        // token's groups stand in.
        _current ??= knowledge.Principal is { Kind: not PrincipalKind.System } principal
            ? new CallerAccess(principal.Subject, workspace.Role, [principal.AccessPrincipals[0], .. principal.AccessPrincipals.Skip(1).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)])
            : workspace.User is not { } user
            ? CallerAccess.Nobody
            : new CallerAccess(user, workspace.Role, [DocumentAccess.User(user), .. CallerClaims.Groups(http.HttpContext?.User).Order(StringComparer.Ordinal).Select(DocumentAccess.Group)]);
        return Task.FromResult(_current);
    }
}

/// <summary>
/// The default directory (L09, section 4): a source's principals are taken as they are, as the identity provider names
/// them. A deployment whose sources name principals otherwise registers its own.
/// </summary>
internal sealed class IdentityDirectory : IPrincipalDirectory
{
    /// <inheritdoc />
    public ValueTask<IReadOnlyList<string>> ResolveAsync(TenantId tenant, IReadOnlyCollection<string> sourcePrincipals, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(sourcePrincipals);
        return ValueTask.FromResult<IReadOnlyList<string>>([.. sourcePrincipals]);
    }
}

/// <summary>The errors of the decisions.</summary>
internal static class AccessErrors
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
