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

    /// <summary>Opens the scope. Dispose it to close it; scopes close in the reverse order of opening. A person given with a role takes the
    /// role's permissions in every component when given none (<see cref="PermissionMap"/>), and carries the role as the group
    /// <c>role:&lt;role&gt;</c> (<see cref="WorkspaceRoles.ToGroup"/>), by which an approval assigned to the role is decided here and in the
    /// components; a directory group of that form is never a person's to carry, with a role or without one.</summary>
    /// <exception cref="InvalidOperationException">A scope of another workspace is open and no system scope is.</exception>
    public static IDisposable Begin(Principal principal, WorkspaceRole? role = null) => Begin(principal, role, []);

    /// <summary>Opens the scope of a key, with the apps it is scoped to.</summary>
    public static IDisposable Begin(Principal principal, WorkspaceRole? role, IReadOnlyList<Guid> keyApps)
    {
        ArgumentNullException.ThrowIfNull(keyApps);
        ArgumentNullException.ThrowIfNull(principal);
        if (principal.Kind == PrincipalKind.User)
        {
            if (principal.Permissions.Count == 0 && role is { } r)
            {
                principal = principal.WithPermissions(PermissionMap.For(r));
            }

            var groups = WithRole(principal.Groups, role);
            if (!groups.SequenceEqual(principal.Groups, StringComparer.Ordinal))
            {
                principal = principal with { Groups = groups };
            }
        }

        var store = WorkspaceScope.Begin(principal.Workspace, role: role);
        var parent = _current.Value;
        var frame = new Frame(principal, role, keyApps, parent);
        _current.Value = frame;
        Activity.Current?.SetTag(TenantAttribute, principal.Workspace.Value);
        return new Scope(frame, store);
    }

    /// <summary>A person's groups with their role's group: the directory's, less any that names a role, and the role's when they have one.</summary>
    public static IReadOnlyList<string> WithRole(IReadOnlyList<string> groups, WorkspaceRole? role)
    {
        ArgumentNullException.ThrowIfNull(groups);
        var own = groups.Where(g => !g.StartsWith(WorkspaceRoles.GroupPrefix, StringComparison.Ordinal));
        return role is { } r ? [.. own, r.ToGroup()] : [.. own];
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
