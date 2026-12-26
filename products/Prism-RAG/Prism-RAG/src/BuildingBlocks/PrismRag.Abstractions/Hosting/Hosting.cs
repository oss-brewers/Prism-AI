using System.Linq.Expressions;
using PrismRag.Abstractions.Access;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Hosting;

/// <summary>What the host's authentication produced for the current request (L01, section 6).</summary>
public interface IPrincipalAccessor
{
    /// <summary>The caller of the current request, or null when it is not authenticated or there is no request.</summary>
    KnowledgePrincipal? Current { get; }
}

/// <summary>
/// Decides what the caller may do on the knowledge side (L01, section 6; L09, section 3). The members are those the
/// knowledge modules use today: a decision that tells forbidden from not found, and the filters of list queries. Until
/// the Access module's authoriser (C3.4) the Identity module implements it over its permission service.
/// </summary>
public interface IKnowledgeAuthorizer
{
    /// <summary>The decision for the caller, with the key scope the endpoint requires, if any.</summary>
    /// <param name="permission">The family of action.</param>
    /// <param name="resource">The resource.</param>
    /// <param name="scope">The key scope the endpoint requires, if any.</param>
    /// <param name="cancellationToken">Cancels the decision.</param>
    ValueTask<PermissionDecision> DecideAsync(Permission permission, ResourceRef resource, string? scope, CancellationToken cancellationToken);

    /// <summary>Whether the caller may.</summary>
    /// <param name="permission">The family of action.</param>
    /// <param name="resource">The resource.</param>
    /// <param name="cancellationToken">Cancels the decision.</param>
    ValueTask<bool> CanAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken);

    /// <summary>Success, or the error to answer with: forbidden, or not found where the caller may not know the resource exists.</summary>
    /// <param name="permission">The family of action.</param>
    /// <param name="resource">The resource.</param>
    /// <param name="cancellationToken">Cancels the decision.</param>
    ValueTask<Result> EnsureAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken);

    /// <summary>The resources of a list query the caller may read: their own, and every one shared with the tenant.</summary>
    /// <param name="source">The query.</param>
    IQueryable<T> FilterReadable<T>(IQueryable<T> source)
        where T : class, IShareable;

    /// <summary>The resources of a list query the caller may read, those granted to the caller or a group of theirs included.</summary>
    /// <param name="source">The query.</param>
    /// <param name="kind">The kind of resource the query lists.</param>
    /// <param name="granted">The test of a resource whose id is among those given.</param>
    /// <param name="cancellationToken">Stops the lookup of the grants.</param>
    ValueTask<IQueryable<T>> FilterReadableAsync<T>(IQueryable<T> source, string kind, Func<IReadOnlyCollection<string>, Expression<Func<T, bool>>> granted, CancellationToken cancellationToken)
        where T : class, IShareable;
}

/// <summary>
/// Maps the principals a source reports on a document (an e-mail address, a group of the source) to the tenant's own
/// subjects and groups (L01, section 6; L09). The default returns what it is given.
/// </summary>
public interface IPrincipalDirectory
{
    /// <summary>The tenant's access principals for the source's principals.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="sourcePrincipals">The principals the source reported.</param>
    /// <param name="cancellationToken">Cancels the lookup.</param>
    ValueTask<IReadOnlyList<string>> ResolveAsync(WorkspaceId tenant, IReadOnlyCollection<string> sourcePrincipals, CancellationToken cancellationToken);
}
