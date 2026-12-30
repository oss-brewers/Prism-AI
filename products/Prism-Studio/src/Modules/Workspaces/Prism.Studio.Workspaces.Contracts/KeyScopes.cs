using System.Collections.Frozen;
using System.Text.Json;
using Prism.Studio.Kernel;

namespace Prism.Studio.Workspaces;

/// <summary>What the scope of an API key holds (L08, section 1.2): a list of permissions and, optionally, of apps. A key holds no role: its
/// scope's permissions are what it may do, on the routes that are open to keys at all, and never more than the role of the person it acts
/// for, or who made it, still holds in the workspace.</summary>
public static class KeyScopes
{
    /// <summary>The scope of a key made without naming permissions, and of a development key: to use the apps open to it, and to read their
    /// runs with their content, which is what a key did before scopes were enforced.</summary>
    public static IReadOnlySet<Permission> Default { get; } = new[] { Permission.UseApps, Permission.ReadRuns, Permission.ReadRunContent }.ToFrozenSet();

    /// <summary>No permission: the scope of a key whose person is no longer a member, and of anything that is not a key.</summary>
    public static IReadOnlySet<Permission> None { get; } = FrozenSet<Permission>.Empty;

    /// <summary>The name of a permission in a key's scope: the permission's name in camel case, such as <c>useApps</c> or <c>readRuns</c>.</summary>
    public static string NameOf(Permission permission) => JsonNamingPolicy.CamelCase.ConvertName(permission.ToString());

    /// <summary>The names a scope may hold.</summary>
    public static IReadOnlyList<string> Names { get; } = [.. Enum.GetValues<Permission>().Select(NameOf)];

    /// <summary>Reads a permission's name, whatever its case; never a number.</summary>
    public static bool TryParse(string? name, out Permission permission)
    {
        permission = default;
        return name is { Length: > 0 } && !char.IsAsciiDigit(name[0]) && name[0] != '-' && name[0] != '+'
            && Enum.TryParse(name, ignoreCase: true, out permission) && Enum.IsDefined(permission);
    }

    /// <summary>The permissions a scope names: the default when it names none; a name that is no permission gives nothing.</summary>
    public static IReadOnlySet<Permission> Named(IReadOnlyList<string> permissions)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        if (permissions.Count == 0)
        {
            return Default;
        }

        var named = new HashSet<Permission>();
        foreach (var name in permissions)
        {
            if (TryParse(name, out var permission))
            {
                named.Add(permission);
            }
        }

        return named;
    }

    /// <summary>What a key may do: what its scope names, and, when a person caps it (the person it acts for, or the person who made it), only
    /// what that person's role in the workspace holds today: nothing once they are no member.</summary>
    /// <param name="permissions">The scope's permissions, as stored.</param>
    /// <param name="capped">Whether a person caps the key.</param>
    /// <param name="role">That person's role in the workspace; null when they are no longer a member.</param>
    public static IReadOnlySet<Permission> Effective(IReadOnlyList<string> permissions, bool capped, WorkspaceRole? role)
    {
        var named = Named(permissions);
        if (!capped)
        {
            return named;
        }

        if (role is not { } held)
        {
            return None;
        }

        var allowed = RolePermissions.Of(held);
        return named.Where(allowed.Contains).ToFrozenSet();
    }
}

/// <summary>Opens a route of a workspace to API keys (L08, sections 1.2 and 3): the metadata of an endpoint that a key reaches when its scope
/// holds one of the permissions. A route without it, and without an entry in the table of the routes open to keys, is closed to every key.</summary>
/// <param name="AnyOf">The permissions, any one of which opens the route.</param>
public sealed record KeyAccess(params Permission[] AnyOf);
