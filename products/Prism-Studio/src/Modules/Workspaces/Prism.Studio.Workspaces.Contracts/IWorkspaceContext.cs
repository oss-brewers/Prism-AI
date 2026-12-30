using Prism.Studio.Kernel;

namespace Prism.Studio.Workspaces;

/// <summary>The workspace the current work acts for, and who for (L01, section 9; L08, section 2). Every module reads it; only the
/// request pipeline, a job and the scheduler open it.</summary>
public interface IWorkspaceContext
{
    /// <summary>The workspace, or null outside every scope.</summary>
    WorkspaceId? Current { get; }

    /// <summary>The principal the work acts for, without component permissions; null outside every scope.</summary>
    Principal? Principal { get; }

    /// <summary>The principal's role in the workspace, when it is a member.</summary>
    WorkspaceRole? Role { get; }

    /// <summary>The apps a key is scoped to, beyond those open to keys; empty for a member.</summary>
    IReadOnlyList<Guid> KeyApps => [];

    /// <summary>What a key may do (<see cref="KeyScopes"/>): the permissions of its scope, capped by the role of the person it acts for or
    /// who made it; the default scope for a key that names none; empty for anything that is not a key.</summary>
    IReadOnlySet<Permission> KeyPermissions => IsKey ? KeyScopes.Default : KeyScopes.None;

    /// <summary>Whether the work acts for a key rather than a person.</summary>
    bool IsKey => Principal is { Kind: PrincipalKind.Service } p && p.Subject.StartsWith("key:", StringComparison.Ordinal);

    /// <summary>Whether the work acts for an embed token, which opens one app (<see cref="KeyApps"/>) and nothing else (T4.7).</summary>
    bool IsEmbed => Principal is { Kind: PrincipalKind.Service } p && p.Subject.StartsWith("embed:", StringComparison.Ordinal);

    /// <summary>The workspace.</summary>
    /// <exception cref="InvalidOperationException">No workspace scope is open.</exception>
    WorkspaceId RequireWorkspace() => Current ?? throw new InvalidOperationException("No workspace scope is open: the work has no workspace to act for.");

    /// <summary>The principal.</summary>
    /// <exception cref="InvalidOperationException">No workspace scope is open.</exception>
    Principal RequirePrincipal() => Principal ?? throw new InvalidOperationException("No workspace scope is open: the work has no principal to act for.");
}
