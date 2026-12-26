using System.Security.Claims;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Access;

// Transitional (C1.3): the platform's workspace context and its membership checks, moved out of the Identity contracts so
// that the infrastructure references no module's contracts. They go with the Identity module in C3.4.

/// <summary>
/// The workspace the current request or job acts in (design document 02, section 7). It is set once, from the
/// credential of a request or the envelope of a job, and everything below reads it from here; no repository
/// takes a workspace as a parameter.
/// </summary>
public interface IWorkspaceContext
{
    /// <summary>The current workspace, or null outside any workspace scope.</summary>
    WorkspaceId? Current { get; }

    /// <summary>The user on whose behalf the work is done, or null for the platform's own work.</summary>
    UserId? User { get; }

    /// <summary>The user's role in the current workspace, or null when there is no user or no workspace.</summary>
    WorkspaceRole? Role { get; }

    /// <summary>Whether the work runs in an explicit, audited system scope, which may cross workspaces.</summary>
    bool IsSystem { get; }
}

/// <summary>Looks up a user's role in a workspace. The Identity module implements it.</summary>
public interface IWorkspaceMembership
{
    /// <summary>The user's role in the workspace, or null when the user is not a member.</summary>
    Task<WorkspaceRole?> RoleOfAsync(UserId user, WorkspaceId workspace, CancellationToken cancellationToken);
}

/// <summary>
/// What a workspace asks of a member beyond the membership, before the member acts in it, such as a second factor
/// (FR-ID-005). The Identity module implements it; workspace resolution and the permission service ask it.
/// </summary>
public interface IWorkspaceAccessPolicy
{
    /// <summary>
    /// Null when the principal, a member, may act in the workspace; otherwise the error that refuses it, such as
    /// <c>WorkspaceErrorCodes.MfaRequired</c>.
    /// </summary>
    ValueTask<Error?> CheckAsync(ClaimsPrincipal principal, UserId user, WorkspaceId workspace, CancellationToken cancellationToken);
}

/// <summary>
/// The cached lookup of memberships that workspace resolution and authorization use. Entries live for a minute
/// at most, and a change of membership evicts them on every host at once.
/// </summary>
public interface IMembershipLookup : IWorkspaceMembership
{
    /// <summary>The user's personal workspace, or null when the user has none (any more).</summary>
    Task<WorkspaceId?> PersonalWorkspaceOfAsync(UserId user, CancellationToken cancellationToken);
}
