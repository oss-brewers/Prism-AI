using System.Diagnostics;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Kernel;

namespace Prism.Studio.Workspaces;

/// <summary>Opens the scope of a workspace and its principal (L08, section 2, step 4): the ambient workspace that the stores write into every
/// transaction, the principal that the planes act for, and the attribute <c>prism.tenant.id</c> on the current span.</summary>
public sealed class WorkspaceContext : IWorkspaceContext
{
    /// <summary>The span attribute of the tenant (design 09, section 4).</summary>
    public const string TenantAttribute = "prism.tenant.id";

    private static readonly AsyncLocal<Frame?> _current = new();

    /// <inheritdoc />
    public WorkspaceId? Current => _current.Value?.Principal.Workspace ?? WorkspaceScope.CurrentWorkspace;

    /// <inheritdoc />
    public Principal? Principal => _current.Value?.Principal;

    /// <inheritdoc />
    public WorkspaceRole? Role => _current.Value?.Role;

    /// <inheritdoc />
    public IReadOnlyList<Guid> KeyApps => _current.Value?.KeyApps ?? [];

    /// <summary>Opens the scope. Dispose it to close it; scopes close in the reverse order of opening. A principal given without
    /// permissions takes its role's, in every component (<see cref="PermissionMap"/>).</summary>
    /// <exception cref="InvalidOperationException">A scope of another workspace is open and no system scope is.</exception>
    public static IDisposable Begin(Principal principal, WorkspaceRole? role = null) => Begin(principal, role, []);

    /// <summary>Opens the scope of a key, with the apps it is scoped to.</summary>
    public static IDisposable Begin(Principal principal, WorkspaceRole? role, IReadOnlyList<Guid> keyApps)
    {
        ArgumentNullException.ThrowIfNull(keyApps);
        ArgumentNullException.ThrowIfNull(principal);
        if (principal.Permissions.Count == 0 && role is { } r && principal.Kind == PrincipalKind.User)
        {
            principal = principal.WithPermissions(PermissionMap.For(r));
        }

        var store = WorkspaceScope.Begin(principal.Workspace, role: role);
        var parent = _current.Value;
        var frame = new Frame(principal, role, keyApps, parent);
        _current.Value = frame;
        Activity.Current?.SetTag(TenantAttribute, principal.Workspace.Value);
        return new Scope(frame, store);
    }

    private sealed record Frame(Principal Principal, WorkspaceRole? Role, IReadOnlyList<Guid> KeyApps, Frame? Parent);

    private sealed class Scope(Frame frame, IDisposable store) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            if (!ReferenceEquals(_current.Value, frame))
            {
                throw new InvalidOperationException("Workspace scopes must be disposed in the reverse order of their opening.");
            }

            _disposed = true;
            _current.Value = frame.Parent;
            store.Dispose();
        }
    }
}
