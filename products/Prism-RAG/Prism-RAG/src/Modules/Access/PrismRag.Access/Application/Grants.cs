using System.Linq.Expressions;
using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Access;
using PrismRag.Access.Contracts;
using PrismRag.Access.Domain;
using PrismRag.Access.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Access.Application;

/// <summary>The grants a user holds, directly or through a group their token names.</summary>
internal interface IGrantLookup
{
    /// <summary>The highest role the subject holds on the resource by a grant, or null when no grant names them or a group of theirs.</summary>
    Task<WorkspaceRole?> RoleOnAsync(string user, IReadOnlyCollection<string> groups, TenantId workspace, ResourceKey resource, CancellationToken cancellationToken);

    /// <summary>The ids of the resources of a kind on which the subject holds a grant.</summary>
    Task<IReadOnlyCollection<string>> GrantedIdsAsync(string user, IReadOnlyCollection<string> groups, TenantId workspace, string kind, CancellationToken cancellationToken);
}

/// <summary>The grants of the module's table, read in the tenant scope of the request; what one request reads is kept for it.</summary>
internal sealed class GrantLookup(AccessDbContext context) : IGrantLookup
{
    private readonly Dictionary<(string, TenantId), List<(string Kind, string Id, WorkspaceRole Role)>> _read = [];

    public async Task<WorkspaceRole?> RoleOnAsync(string user, IReadOnlyCollection<string> groups, TenantId workspace, ResourceKey resource, CancellationToken cancellationToken)
    {
        var grants = await GrantsAsync(user, groups, workspace, cancellationToken).ConfigureAwait(false);
        var roles = grants.Where(grant => grant.Kind == resource.Kind && grant.Id == resource.Id).Select(grant => (WorkspaceRole?)grant.Role).ToList();
        return roles.Count == 0 ? null : roles.Max();
    }

    public async Task<IReadOnlyCollection<string>> GrantedIdsAsync(string user, IReadOnlyCollection<string> groups, TenantId workspace, string kind, CancellationToken cancellationToken) =>
        [.. (await GrantsAsync(user, groups, workspace, cancellationToken).ConfigureAwait(false)).Where(grant => grant.Kind == kind).Select(grant => grant.Id).Distinct(StringComparer.Ordinal)];

    private async Task<List<(string Kind, string Id, WorkspaceRole Role)>> GrantsAsync(string user, IReadOnlyCollection<string> groups, TenantId workspace, CancellationToken cancellationToken)
    {
        if (_read.TryGetValue((user, workspace), out var known))
        {
            return known;
        }

        var id = user;
        var groupIds = groups.ToList();
        var rows = await context.Grants.AsNoTracking()
            .Where(grant => grant.TenantId == workspace
                && ((grant.PrincipalKind == GrantPrincipalKinds.User && grant.PrincipalId == id)
                    || (grant.PrincipalKind == GrantPrincipalKinds.Group && groupIds.Contains(grant.PrincipalId))))
            .Select(grant => new { grant.ResourceKind, grant.ResourceId, grant.Role })
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        known = [.. rows.Select(row => (row.ResourceKind, row.ResourceId, row.Role))];
        _read[(user, workspace)] = known;
        return known;
    }
}

/// <summary>Joins predicates over one parameter, for a query whose test is built from a list.</summary>
internal static class Predicates
{
    /// <summary>Either predicate holds.</summary>
    public static Expression<Func<T, bool>> OrElse<T>(Expression<Func<T, bool>> left, Expression<Func<T, bool>> right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        var parameter = left.Parameters[0];
        var body = new Rebinder(right.Parameters[0], parameter).Visit(right.Body)!;
        return Expression.Lambda<Func<T, bool>>(Expression.OrElse(left.Body, body), parameter);
    }

    private sealed class Rebinder(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : base.VisitParameter(node);
    }
}

/// <summary>
/// The grants on one resource (L09, section 3; FR-ID-024): listing them, granting a role to a user or a group, and revoking.
/// The identity provider owns users and groups, so a grant names them as its tokens do, a subject or a group's name, and
/// Prism-RAG keeps no names of its own; granting again to the same principal changes the role. The endpoints check the
/// caller may change the resource's sharing first.
/// </summary>
internal sealed class ResourceGrantService(AccessDbContext context, IWorkspaceContext workspace, TimeProvider clock)
{
    public async Task<IReadOnlyList<ResourceGrantDto>> ListAsync(ResourceKey resource, CancellationToken cancellationToken)
    {
        var grants = await context.Grants.AsNoTracking().Where(grant => grant.ResourceKind == resource.Kind && grant.ResourceId == resource.Id)
            .OrderBy(grant => grant.CreatedAt).ThenBy(grant => grant.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. grants.Select(Dto)];
    }

    public Task<Result<ResourceGrantDto>> GrantAsync(ResourceKey resource, ResourceGrantRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var kind = request.PrincipalKind?.Trim();
        if (kind is not (GrantPrincipalKinds.User or GrantPrincipalKinds.Group))
        {
            return Task.FromResult<Result<ResourceGrantDto>>(new ValidationError("principalKind", "A grant names a 'user' or a 'group'."));
        }

        return PutAsync(resource, kind, request.PrincipalId, request.Role, "principalId", cancellationToken);
    }

    /// <summary>Grants a role to a principal written as <c>user:&lt;subject&gt;</c> or <c>group:&lt;group&gt;</c> (<c>PUT /grants</c>).</summary>
    public Task<Result<ResourceGrantDto>> PutAsync(ResourceKey resource, string? principal, string? role, CancellationToken cancellationToken) =>
        GrantPrincipal.TryParse(principal, out var kind, out var id)
            ? PutAsync(resource, kind, id, role, "principal", cancellationToken)
            : Task.FromResult<Result<ResourceGrantDto>>(new ValidationError("principal", "A grant names 'user:<subject>' or 'group:<group>'."));

    public async Task<Result> RevokeAsync(ResourceKey resource, Guid grantId, CancellationToken cancellationToken)
    {
        var grant = await context.Grants.FirstOrDefaultAsync(found => found.Id == grantId && found.ResourceKind == resource.Kind && found.ResourceId == resource.Id, cancellationToken).ConfigureAwait(false);
        return await RemoveAsync(grant, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Revokes the grant of a principal written as <c>user:&lt;subject&gt;</c> or <c>group:&lt;group&gt;</c> (<c>DELETE /grants</c>).</summary>
    public async Task<Result> RevokeAsync(ResourceKey resource, string? principal, CancellationToken cancellationToken)
    {
        if (!GrantPrincipal.TryParse(principal, out var kind, out var id))
        {
            return new ValidationError("principal", "A grant names 'user:<subject>' or 'group:<group>'.");
        }

        var grant = await context.Grants.FirstOrDefaultAsync(found => found.ResourceKind == resource.Kind && found.ResourceId == resource.Id && found.PrincipalKind == kind && found.PrincipalId == id, cancellationToken).ConfigureAwait(false);
        return await RemoveAsync(grant, cancellationToken).ConfigureAwait(false);
    }

    private async Task<Result<ResourceGrantDto>> PutAsync(ResourceKey resource, string kind, string? principalId, string? roleName, string principalField, CancellationToken cancellationToken)
    {
        if (workspace.Current is not { } current || workspace.User is not { } caller)
        {
            return Error.Unauthenticated(AccessErrorCodes.TenantMissing, "The credential names no tenant.");
        }

        if (!GrantMatrix.TryParse(roleName, out var role))
        {
            return new ValidationError("role", "The role of a grant is 'reader', 'editor' or 'owner' (or the older 'viewer', 'editor' or 'admin').");
        }

        var principal = principalId?.Trim();
        if (!Subjects.IsValid(principal))
        {
            return new ValidationError(principalField, $"A grant names the user's subject or the group's name, of 1 to {Subjects.MaximumLength} characters.");
        }

        var now = clock.GetUtcNow();
        var grant = await context.Grants.FirstOrDefaultAsync(found => found.ResourceKind == resource.Kind && found.ResourceId == resource.Id && found.PrincipalKind == kind && found.PrincipalId == principal, cancellationToken).ConfigureAwait(false);
        if (grant is null)
        {
            grant = new Grant(IdFactory.System.NewGuid(), current, resource, kind, principal!, role, caller, now);
            context.Grants.Add(grant);
        }
        else
        {
            grant.Change(role, caller, now);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(grant);
    }

    private async Task<Result> RemoveAsync(Grant? grant, CancellationToken cancellationToken)
    {
        if (grant is null)
        {
            return Error.NotFound(AccessErrorCodes.NotFound, "The grant does not exist.");
        }

        context.Grants.Remove(grant);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    private static ResourceGrantDto Dto(Grant grant) => new(
        grant.Id,
        grant.ResourceKind,
        grant.ResourceId,
        grant.PrincipalKind,
        grant.PrincipalId,
        grant.Role.ToWireName(),
        grant.CreatedAt)
    {
        Principal = GrantPrincipal.Format(grant.PrincipalKind, grant.PrincipalId),
    };
}

/// <summary>A grant's principal as L09 writes it: <c>user:&lt;subject&gt;</c> or <c>group:&lt;group&gt;</c>.</summary>
internal static class GrantPrincipal
{
    public static bool TryParse(string? text, out string kind, out string id)
    {
        kind = id = string.Empty;
        var value = text?.Trim();
        var colon = value is null ? -1 : value.AsSpan().IndexOf(':');
        if (colon <= 0)
        {
            return false;
        }

        kind = value![..colon];
        id = value[(colon + 1)..];
        return kind is GrantPrincipalKinds.User or GrantPrincipalKinds.Group && Subjects.IsValid(id);
    }

    public static string Format(string kind, string id) => $"{kind}:{id}";
}
