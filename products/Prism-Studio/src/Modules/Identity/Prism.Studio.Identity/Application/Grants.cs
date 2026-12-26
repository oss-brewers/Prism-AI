using PrismRag.Abstractions.Access;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Search;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Identity.Domain;
using Prism.Studio.Identity.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Application;

/// <summary>The grants a user holds, directly or through a group of theirs, as the permission service reads them.</summary>
internal interface IGrantLookup
{
    /// <summary>The highest role the user holds on the resource by a grant, or null when no grant names them or a group of theirs.</summary>
    Task<WorkspaceRole?> RoleOnAsync(UserId user, WorkspaceId workspace, ResourceKey resource, CancellationToken cancellationToken);

    /// <summary>The ids of the resources of a kind on which the user holds a grant.</summary>
    Task<IReadOnlyCollection<string>> GrantedIdsAsync(UserId user, WorkspaceId workspace, string kind, CancellationToken cancellationToken);
}

/// <summary>
/// The grants of the module's table, read in the workspace scope of the request (row-level security keeps a request to its
/// workspace's grants), and the groups of the user from WP-10.1's group memberships. What one request reads is kept for it.
/// </summary>
internal sealed class GrantLookup(IdentityDbContext context) : IGrantLookup
{
    private readonly Dictionary<(UserId, WorkspaceId), List<(string Kind, string Id, WorkspaceRole Role)>> _read = [];

    public async Task<WorkspaceRole?> RoleOnAsync(UserId user, WorkspaceId workspace, ResourceKey resource, CancellationToken cancellationToken)
    {
        var grants = await GrantsAsync(user, workspace, cancellationToken).ConfigureAwait(false);
        var roles = grants.Where(grant => grant.Kind == resource.Kind && grant.Id == resource.Id).Select(grant => (WorkspaceRole?)grant.Role).ToList();
        return roles.Count == 0 ? null : roles.Max();
    }

    public async Task<IReadOnlyCollection<string>> GrantedIdsAsync(UserId user, WorkspaceId workspace, string kind, CancellationToken cancellationToken) =>
        [.. (await GrantsAsync(user, workspace, cancellationToken).ConfigureAwait(false)).Where(grant => grant.Kind == kind).Select(grant => grant.Id).Distinct(StringComparer.Ordinal)];

    private async Task<List<(string Kind, string Id, WorkspaceRole Role)>> GrantsAsync(UserId user, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        if (_read.TryGetValue((user, workspace), out var known))
        {
            return known;
        }

        var id = user.Value;
        var groups = context.GroupMembers.Where(member => member.UserId == user).Select(member => member.GroupId);
        var rows = await context.ResourceGrants.AsNoTracking()
            .Where(grant => grant.WorkspaceId == workspace
                && ((grant.PrincipalKind == GrantPrincipalKinds.User && grant.PrincipalId == id)
                    || (grant.PrincipalKind == GrantPrincipalKinds.Group && groups.Contains(grant.PrincipalId))))
            .Select(grant => new { grant.ResourceKind, grant.ResourceId, grant.Role })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        known = [.. rows.Select(row => (row.ResourceKind, row.ResourceId, row.Role))];
        _read[(user, workspace)] = known;
        return known;
    }
}

/// <summary>
/// The caller's principals for document-level access (FR-CON-011): their user and the platform groups they belong to, read
/// from WP-10.1's group memberships, with their role in the current workspace. This is the plan's <c>GroupMembership</c>:
/// the memberships themselves are WP-10.1's table, which SCIM keeps.
/// </summary>
internal sealed class GroupMembership(IdentityDbContext context, IWorkspaceContext workspace, IMembershipLookup memberships) : IAccessPrincipals
{
    private CallerAccess? _current;

    public async Task<CallerAccess> CurrentAsync(CancellationToken cancellationToken)
    {
        if (_current is { } known)
        {
            return known;
        }

        if (workspace.User is not { } user)
        {
            return _current = CallerAccess.Nobody;
        }

        // Background work, such as an agent's run, may act for its user without the role the request had: it is read.
        var role = workspace.Role ?? (workspace.Current is { } current ? await memberships.RoleOfAsync(user, current, cancellationToken).ConfigureAwait(false) : null);
        var groups = await context.GroupMembers.AsNoTracking().Where(member => member.UserId == user).Select(member => member.GroupId).ToListAsync(cancellationToken).ConfigureAwait(false);
        return _current = new CallerAccess(user, role, [DocumentAccess.User(user), .. groups.Order().Select(DocumentAccess.Group)]);
    }
}

/// <summary>The users by address and the groups by provider id or name, for the mapping of a source's principals (FR-CON-011).</summary>
internal sealed class PrincipalDirectory(IdentityDbContext context) : IPrincipalDirectory
{
    private const int MaximumNames = 1000;

    public async Task<DirectoryMatches> FindAsync(IReadOnlyCollection<string> emails, IReadOnlyCollection<string> groups, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(emails);
        ArgumentNullException.ThrowIfNull(groups);
        var addresses = emails.Where(email => !string.IsNullOrWhiteSpace(email)).Select(email => email.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaximumNames).ToList();
        var names = groups.Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).Take(MaximumNames).ToList();
        var users = new Dictionary<string, UserId>(StringComparer.OrdinalIgnoreCase);
        if (addresses.Count > 0)
        {
            // The address column compares without case (citext).
            foreach (var found in await context.Users.AsNoTracking().Where(user => addresses.Contains(user.Email) && user.Status == UserStatus.Active)
                .Select(user => new { user.Id, user.Email }).ToListAsync(cancellationToken).ConfigureAwait(false))
            {
                users[found.Email] = found.Id;
            }
        }

        var matched = new Dictionary<string, Guid>(StringComparer.OrdinalIgnoreCase);
        if (names.Count > 0)
        {
            // Each name matched without case on the provider's id or the name, a hundred names to a query.
            var found = new List<(Guid Id, string? ExternalId, string DisplayName)>();
            foreach (var chunk in names.Chunk(100))
            {
                var test = chunk.Select(name => Like(Escape(name))).Aggregate(Predicates.OrElse);
                found.AddRange((await context.Groups.AsNoTracking().Where(test).Select(group => new { group.Id, group.ExternalId, group.DisplayName })
                    .ToListAsync(cancellationToken).ConfigureAwait(false)).Select(group => (group.Id, group.ExternalId, group.DisplayName)));
            }

            foreach (var name in names)
            {
                // The provider's id names a group before a name does, as names need not be unique.
                var byId = found.Where(candidate => string.Equals(candidate.ExternalId, name, StringComparison.OrdinalIgnoreCase)).Select(candidate => (Guid?)candidate.Id).Order().FirstOrDefault();
                var byName = found.Where(candidate => string.Equals(candidate.DisplayName, name, StringComparison.OrdinalIgnoreCase)).Select(candidate => (Guid?)candidate.Id).Order().FirstOrDefault();
                if ((byId ?? byName) is { } group)
                {
                    matched[name] = group;
                }
            }
        }

        return new DirectoryMatches(users, matched);
    }

    private static System.Linq.Expressions.Expression<Func<Group, bool>> Like(string pattern) =>
        group => EF.Functions.ILike(group.DisplayName, pattern, "\\") || (group.ExternalId != null && EF.Functions.ILike(group.ExternalId, pattern, "\\"));

    // A name is matched as it is: the wildcards of LIKE are escaped.
    public static string Escape(string name) => name.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("%", "\\%", StringComparison.Ordinal).Replace("_", "\\_", StringComparison.Ordinal);
}

/// <summary>Joins predicates over one parameter, for a query whose test is built from a list.</summary>
internal static class Predicates
{
    /// <summary>Either predicate holds.</summary>
    public static System.Linq.Expressions.Expression<Func<T, bool>> OrElse<T>(System.Linq.Expressions.Expression<Func<T, bool>> left, System.Linq.Expressions.Expression<Func<T, bool>> right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        var parameter = left.Parameters[0];
        var body = new Rebinder(right.Parameters[0], parameter).Visit(right.Body)!;
        return System.Linq.Expressions.Expression.Lambda<Func<T, bool>>(System.Linq.Expressions.Expression.OrElse(left.Body, body), parameter);
    }

    private sealed class Rebinder(System.Linq.Expressions.ParameterExpression from, System.Linq.Expressions.ParameterExpression to) : System.Linq.Expressions.ExpressionVisitor
    {
        protected override System.Linq.Expressions.Expression VisitParameter(System.Linq.Expressions.ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}

/// <summary>
/// The grants of a resource (FR-ID-024): who holds which role on it, granting to a member of the workspace or a platform
/// group, changing a role by granting again, and revoking. The route has already checked that the caller may manage the
/// resource's access (<see cref="Permission.Delete"/>), as for its sharing scope.
/// </summary>
internal sealed class ResourceGrantService(IdentityDbContext context, IWorkspaceContext workspace, IMembershipLookup memberships, TimeProvider clock)
{
    private const int MaximumGroups = 50;

    public async Task<IReadOnlyList<ResourceGrantDto>> ListAsync(ResourceKey resource, CancellationToken cancellationToken)
    {
        var grants = await context.ResourceGrants.AsNoTracking().Where(grant => grant.ResourceKind == resource.Kind && grant.ResourceId == resource.Id)
            .OrderBy(grant => grant.CreatedAt).ThenBy(grant => grant.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        var users = grants.Where(grant => grant.PrincipalKind == GrantPrincipalKinds.User).Select(grant => new UserId(grant.PrincipalId)).ToList();
        var groups = grants.Where(grant => grant.PrincipalKind == GrantPrincipalKinds.Group).Select(grant => grant.PrincipalId).ToList();
        var userNames = await context.Users.AsNoTracking().Where(user => users.Contains(user.Id)).Select(user => new { user.Id, user.DisplayName, user.Email })
            .ToDictionaryAsync(user => user.Id.Value, user => string.IsNullOrWhiteSpace(user.DisplayName) ? user.Email : $"{user.DisplayName} <{user.Email}>", cancellationToken).ConfigureAwait(false);
        var groupNames = await context.Groups.AsNoTracking().Where(group => groups.Contains(group.Id))
            .ToDictionaryAsync(group => group.Id, group => group.DisplayName, cancellationToken).ConfigureAwait(false);
        return [.. grants.Select(grant => Dto(grant, (grant.PrincipalKind == GrantPrincipalKinds.User ? userNames : groupNames).GetValueOrDefault(grant.PrincipalId) ?? string.Empty))];
    }

    public async Task<Result<ResourceGrantDto>> GrantAsync(ResourceKey resource, ResourceGrantRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (workspace.Current is not { } current || workspace.User is not { } caller)
        {
            return Error.Validation(WorkspaceErrorCodes.Required, $"Name the workspace in the {WorkspaceHeaders.WorkspaceId} header.");
        }

        if (!WorkspaceRoles.TryParse(request.Role, out var role) || !GrantMatrix.Roles.Contains(role))
        {
            return new ValidationError("role", "The role of a grant is 'viewer', 'editor' or 'admin'.");
        }

        string name;
        Guid principal;
        switch (request.PrincipalKind?.Trim())
        {
            case GrantPrincipalKinds.User:
                if (!TryUser(request.PrincipalId, out var user) || await memberships.RoleOfAsync(user, current, cancellationToken).ConfigureAwait(false) is null
                    || await context.Users.AsNoTracking().Where(found => found.Id == user && found.Status == UserStatus.Active).Select(found => new { found.DisplayName, found.Email }).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false) is not { } member)
                {
                    return Error.Validation(GrantErrorCodes.NotAMember, "A grant names a member of the workspace.");
                }

                principal = user.Value;
                name = string.IsNullOrWhiteSpace(member.DisplayName) ? member.Email : $"{member.DisplayName} <{member.Email}>";
                break;
            case GrantPrincipalKinds.Group:
                if (!Guid.TryParse(request.PrincipalId, out var group)
                    || await context.Groups.AsNoTracking().Where(found => found.Id == group).Select(found => found.DisplayName).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false) is not { } groupName)
                {
                    return Error.Validation(GrantErrorCodes.UnknownGroup, "No group has that id.");
                }

                principal = group;
                name = groupName;
                break;
            default:
                return new ValidationError("principalKind", "A grant names a 'user' or a 'group'.");
        }

        var now = clock.GetUtcNow();
        var kind = request.PrincipalKind!.Trim();
        var grant = await context.ResourceGrants.FirstOrDefaultAsync(found => found.ResourceKind == resource.Kind && found.ResourceId == resource.Id && found.PrincipalKind == kind && found.PrincipalId == principal, cancellationToken).ConfigureAwait(false);
        if (grant is null)
        {
            grant = new ResourceGrant(IdFactory.System.NewGuid(), current, resource, kind, principal, role, caller, now);
            context.ResourceGrants.Add(grant);
        }
        else
        {
            grant.Change(role, caller, now);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(grant, name);
    }

    public async Task<Result> RevokeAsync(ResourceKey resource, Guid grantId, CancellationToken cancellationToken)
    {
        var grant = await context.ResourceGrants.FirstOrDefaultAsync(found => found.Id == grantId && found.ResourceKind == resource.Kind && found.ResourceId == resource.Id, cancellationToken).ConfigureAwait(false);
        if (grant is null)
        {
            return Error.NotFound(GrantErrorCodes.NotFound, "The grant does not exist.");
        }

        context.ResourceGrants.Remove(grant);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    /// <summary>The groups whose name starts with the text given, for the picker; the first 50 by name.</summary>
    public async Task<IReadOnlyList<GrantableGroupDto>> GroupsAsync(string? search, CancellationToken cancellationToken)
    {
        var query = context.Groups.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var prefix = PrincipalDirectory.Escape(search.Trim()) + "%";
            query = query.Where(group => EF.Functions.ILike(group.DisplayName, prefix, "\\"));
        }

        return await query.OrderBy(group => group.DisplayName).ThenBy(group => group.Id).Take(MaximumGroups)
            .Select(group => new GrantableGroupDto(group.Id, group.DisplayName)).ToListAsync(cancellationToken).ConfigureAwait(false);
    }

    private static bool TryUser(string? text, out UserId user)
    {
        if (UserId.TryParse(text, out user))
        {
            return true;
        }

        if (Guid.TryParse(text, out var plain))
        {
            user = new UserId(plain);
            return true;
        }

        return false;
    }

    private static ResourceGrantDto Dto(ResourceGrant grant, string name) => new(
        grant.Id,
        grant.ResourceKind,
        grant.ResourceId,
        grant.PrincipalKind,
        grant.PrincipalKind == GrantPrincipalKinds.User ? new UserId(grant.PrincipalId).ToString() : grant.PrincipalId.ToString(),
        name,
        grant.Role.ToWireName(),
        grant.CreatedAt);
}
