using System.Linq.Expressions;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Hosting;
using Prism.Studio.Identity.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace Prism.Studio.Identity.Application;

/// <summary>
/// The knowledge side's caller and authoriser over the platform's identity (work package C1.1): the knowledge modules ask
/// <see cref="IKnowledgeAuthorizer"/>, and this bridge answers exactly as the platform's permission service does, until
/// the Access module's authoriser replaces it (C3.4). The directory passes source principals through unchanged.
/// </summary>
/// <param name="permissions">The platform's permission service.</param>
/// <param name="context">The context of the current work.</param>
internal sealed class IdentityKnowledgeBridge(IPermissionService permissions, IKnowledgeContext context) : IKnowledgeAuthorizer, IPrincipalAccessor, PrismRag.Abstractions.Hosting.IPrincipalDirectory
{
    /// <inheritdoc />
    public KnowledgePrincipal? Current => context.Principal;

    /// <inheritdoc />
    public ValueTask<PermissionDecision> DecideAsync(Permission permission, ResourceRef resource, string? scope, CancellationToken cancellationToken) =>
        permissions.DecideAsync(permission, resource, scope, cancellationToken);

    /// <inheritdoc />
    public ValueTask<bool> CanAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken) =>
        permissions.CanAsync(permission, resource, cancellationToken);

    /// <inheritdoc />
    public ValueTask<Result> EnsureAsync(Permission permission, ResourceRef resource, CancellationToken cancellationToken) =>
        permissions.EnsureAsync(permission, resource, cancellationToken);

    /// <inheritdoc />
    public IQueryable<T> FilterReadable<T>(IQueryable<T> source)
        where T : class, IShareable => permissions.FilterReadable(source);

    /// <inheritdoc />
    public ValueTask<IQueryable<T>> FilterReadableAsync<T>(IQueryable<T> source, string kind, Func<IReadOnlyCollection<string>, Expression<Func<T, bool>>> granted, CancellationToken cancellationToken)
        where T : class, IShareable => permissions.FilterReadableAsync(source, kind, granted, cancellationToken);

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<string>> ResolveAsync(WorkspaceId tenant, IReadOnlyCollection<string> sourcePrincipals, CancellationToken cancellationToken) =>
        ValueTask.FromResult<IReadOnlyList<string>>([.. sourcePrincipals]);
}
