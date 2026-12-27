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
/// <param name="User">The user who acts, if one does.</param>
/// <param name="Role">Their role in the current tenant.</param>
/// <param name="Principals">Their principals, as the index writes them.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CallerAccess(UserId? User, WorkspaceRole? Role, IReadOnlyList<string> Principals)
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

/// <summary>
/// The tenants Prism-RAG holds data for, for work of the scheduler that goes through each of them, such as the purge of
/// temporary blobs past their retention. Moved from the Identity contracts (C3.4); C3.5's tenants table implements it.
/// </summary>
public interface IWorkspaceDirectory
{
    /// <summary>The ids of every tenant that is not being erased.</summary>
    Task<IReadOnlyList<WorkspaceId>> ListAsync(CancellationToken cancellationToken);

    /// <summary>Whether the tenant exists and is not being erased, so that work arriving late for it writes nothing more.</summary>
    Task<bool> IsActiveAsync(WorkspaceId workspace, CancellationToken cancellationToken);
}
