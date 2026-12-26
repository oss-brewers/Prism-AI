using System.Linq.Expressions;
using PrismRag.SharedKernel;
using PrismRag.Abstractions.Access;

namespace Prism.Studio.Identity.Contracts;

/// <summary>
/// Decides whether the caller may act (design document 07, section 3.1): an active principal, a member of the
/// resource's workspace, with a key's scope and resource scope where a key is used, and the role matrix applied to
/// the resource's sharing scope and owner; then, where those refuse, the explicit grants on the resource to the caller or
/// a group of theirs (FR-ID-024). The Identity module implements it.
/// </summary>
public interface IPermissionService
{
    /// <summary>The decision for the caller, with the key scope the endpoint requires, if any.</summary>
    ValueTask<PermissionDecision> DecideAsync(Permission permission, ResourceRef resource, string? scope, CancellationToken cancellationToken);

    /// <summary>Whether the caller may.</summary>
    ValueTask<bool> CanAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken);

    /// <summary>Success, or the error to answer with: forbidden, or not found where the caller may not know the resource exists.</summary>
    ValueTask<Result> EnsureAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken);

    /// <summary>The resources of a list query the caller may read: their own, and every one shared with the workspace.</summary>
    IQueryable<T> FilterReadable<T>(IQueryable<T> source)
        where T : class, IShareable;

    /// <summary>
    /// The resources of a list query the caller may read: their own, every one shared with the workspace, and those of
    /// the kind on which the caller or a group of theirs holds a grant (FR-ID-024).
    /// </summary>
    /// <param name="source">The query.</param>
    /// <param name="kind">The kind of resource the query lists, such as <c>dataset</c>.</param>
    /// <param name="granted">The test of a resource whose id is among those given, which the module writes over its own ids.</param>
    /// <param name="cancellationToken">Stops the lookup of the grants.</param>
    ValueTask<IQueryable<T>> FilterReadableAsync<T>(IQueryable<T> source, string kind, Func<IReadOnlyCollection<string>, Expression<Func<T, bool>>> granted, CancellationToken cancellationToken)
        where T : class, IShareable;
}

