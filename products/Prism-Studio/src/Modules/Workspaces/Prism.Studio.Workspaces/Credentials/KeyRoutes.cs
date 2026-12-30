using System.Collections.Frozen;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Infrastructure.Api;

namespace Prism.Studio.Workspaces.Credentials;

/// <summary>The routes of a workspace that are open to API keys, each with the permissions of a key's scope that open it (L08, sections 1.2 and
/// 3): one static table, by the route's name, as <see cref="PermissionMap"/> is for the components. A key holds no role, so no route's own check
/// of a role lets it in; this table is what it reaches. Every other route of a workspace is closed to keys, whatever their scope: a key runs
/// apps and reads their runs, and manages nothing. A route may also declare itself with <see cref="KeyAccess"/>.</summary>
public static class KeyRoutes
{
    private static readonly Permission[] Use = [Permission.UseApps];
    private static readonly Permission[] ReadRuns = [Permission.ReadRuns];
    private static readonly Permission[] UseOrReadRuns = [Permission.UseApps, Permission.ReadRuns];
    private static readonly Permission[] ReadOrUse = [Permission.Read, Permission.UseApps];

    private static readonly FrozenDictionary<string, Permission[]> Table = new Dictionary<string, Permission[]>(StringComparer.Ordinal)
    {
        // The apps a key may run (those open to keys, and those of its scope), as their lists show them.
        ["ListApps"] = ReadOrUse,
        ["GetApp"] = ReadOrUse,

        // Running an app, and what belongs to a run in progress: its question answered, the run started again or stopped.
        ["StartRun"] = Use,
        ["AnswerRun"] = Use,
        ["RerunRun"] = Use,
        ["CancelRun"] = Use,

        // A run and its events: read by a key that started it, to follow it, and by one that reads the runs of its apps.
        ["GetRun"] = UseOrReadRuns,
        ["GetRunEvents"] = UseOrReadRuns,

        // The runs of the apps a key may use, and a run's trace.
        ["ListRuns"] = ReadRuns,
        ["GetRunTrace"] = ReadRuns,

        // A chat app's sessions, and a search app's search.
        ["ListChatSessions"] = Use,
        ["ChangeChatSession"] = Use,
        ["DeleteChatSession"] = Use,
        ["ListChatMessages"] = Use,
        ["SendChatMessage"] = Use,
        ["CancelChatSession"] = Use,
        ["RateChatAnswer"] = Use,
        ["UploadChatAttachment"] = Use,
        ["SearchApp"] = Use,
    }.ToFrozenDictionary(StringComparer.Ordinal);

    /// <summary>The names of the routes open to keys.</summary>
    public static IReadOnlyCollection<string> Names => Table.Keys;

    /// <summary>The permissions that open a route to a key, any one of them; null for a route closed to keys.</summary>
    public static IReadOnlyList<Permission>? Of(string routeName) => Table.TryGetValue(routeName, out var permissions) ? permissions : null;

    /// <summary>The permissions that open an endpoint to a key: what the endpoint declares (<see cref="KeyAccess"/>), else the table's entry of
    /// its name; null for an endpoint closed to keys.</summary>
    public static IReadOnlyList<Permission>? Of(Endpoint? endpoint)
    {
        if (endpoint is null)
        {
            return null;
        }

        if (endpoint.Metadata.GetMetadata<KeyAccess>() is { } declared)
        {
            return declared.AnyOf;
        }

        return endpoint.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName is { } name ? Of(name) : null;
    }

    /// <summary>The refusal of a key whose scope holds none of the permissions that open a route: <c>studio.auth.forbidden</c>, naming them.</summary>
    public static Error Refused(IReadOnlyList<Permission> needed)
    {
        ArgumentNullException.ThrowIfNull(needed);
        var names = string.Join(" or ", needed.Select(KeyScopes.NameOf));
        return StudioErrors.Create(StudioErrors.AuthForbidden, $"The key's scope does not hold {names}, or the person it was made by no longer does.") with
        {
            Details = new Dictionary<string, string> { ["permission"] = string.Join(",", needed.Select(KeyScopes.NameOf)) },
        };
    }

    /// <summary>The refusal of a key on a route that is closed to keys.</summary>
    public static Error Closed() =>
        StudioErrors.Create(StudioErrors.AuthForbidden, "An API key does not reach this route: a key uses the apps of its scope and reads their runs.");
}

/// <summary>Closes the routes of a workspace to an API key beyond its scope (L08, section 1.2): a key reaches a route only when the route is
/// open to keys (<see cref="KeyRoutes"/>) and the key's scope, within what the person who made it still holds, has one of its permissions.
/// A member, a development caller in a role and every other principal pass: their routes check their role.</summary>
public sealed class KeyRouteGate(IWorkspaceContext workspace) : IWorkspaceRouteGate
{
    /// <inheritdoc />
    public Error? Check(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (!workspace.IsKey)
        {
            return null;
        }

        if (KeyRoutes.Of(context.GetEndpoint()) is not { } needed)
        {
            return KeyRoutes.Closed();
        }

        var held = workspace.KeyPermissions;
        return needed.Any(held.Contains) ? null : KeyRoutes.Refused(needed);
    }
}
