using System.Diagnostics.CodeAnalysis;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Access;

/// <summary>The wire names of the principals a grant names.</summary>
public static class GrantPrincipalKinds
{
    /// <summary>A user of the tenant.</summary>
    public const string User = "user";

    /// <summary>A group the caller's credential names, whose members hold the grant.</summary>
    public const string Group = "group";
}

/// <summary>
/// Who the caller is for document-level access (FR-CON-011; L09, section 4): their principals, the user and the groups
/// they belong to, and their role in the tenant. A caller who is no user has no principal and no role. Moved from the
/// Identity contracts (C3.4); the Access module implements <see cref="IAccessPrincipals"/>.
/// </summary>
/// <param name="User">The subject who acts, if one does.</param>
/// <param name="Role">Their role in the current tenant.</param>
/// <param name="Principals">Their principals, as the index writes them.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CallerAccess(string? User, WorkspaceRole? Role, IReadOnlyList<string> Principals)
{
    /// <summary>No one: no principal, no role.</summary>
    public static CallerAccess Nobody { get; } = new(null, null, []);

    /// <summary>The tenant's owners and admins see every document of the datasets they may read.</summary>
    public bool SeesEveryDocument => Role is { } role && role.IsAtLeast(WorkspaceRole.Admin);
}

/// <summary>The caller's principals for document-level access: their user, and the groups their credential names.</summary>
public interface IAccessPrincipals
{
    /// <summary>The caller's access in the current tenant.</summary>
    Task<CallerAccess> CurrentAsync(CancellationToken cancellationToken);
}

/// <summary>Where a tenant stands in its lifecycle (L02, section 8; L09, section 1).</summary>
public enum TenantLifecycleState
{
    /// <summary>Its requests and jobs are served.</summary>
    Active = 0,

    /// <summary>An operator suspended it: its requests are refused with 403.</summary>
    Suspended = 1,

    /// <summary>It is being erased: its requests are refused with 410 and its queued jobs are dropped.</summary>
    Erasing = 2,
}

/// <summary>
/// The tenants Prism-RAG holds data for, and where each stands: for the principal middleware, which refuses a suspended
/// or erasing tenant's requests; for the job workers, which drop an erasing tenant's jobs; and for work of the scheduler
/// that goes through each tenant, such as the purge of temporary blobs past their retention. C3.5's tenants table
/// implements it.
/// </summary>
public interface ITenantDirectory
{
    /// <summary>The ids of every tenant that is not being erased.</summary>
    Task<IReadOnlyList<TenantId>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Whether the tenant is active: neither suspended nor being erased, so that work arriving late for it writes nothing more.</summary>
    Task<bool> IsActiveAsync(TenantId tenant, CancellationToken cancellationToken);

    /// <summary>Where the tenant stands; a tenant without a row is active.</summary>
    Task<TenantLifecycleState> StateAsync(TenantId tenant, CancellationToken cancellationToken);

    /// <summary>
    /// The tenant's own domains, in lower case: a source item shared with one of them is open to every reader of its
    /// dataset, and one shared with any other domain grants nobody (L05, section 6). None by default.
    /// </summary>
    Task<IReadOnlyList<string>> OwnDomainsAsync(TenantId tenant, CancellationToken cancellationToken) => Task.FromResult<IReadOnlyList<string>>([]);
}
