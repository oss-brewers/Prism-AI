using System.Text;
using Prism.Studio.Apps;
using Prism.Studio.Planes;

namespace Prism.Studio.Operate.Inbox;

/// <summary>Who may decide or answer an item of the inbox (T11.2; design 09, section 2.2): one who holds the permission and whom the item names,
/// directly, by a group or by a role, or anyone who holds it when the item names no one; never the one who asked, where the rule that a requester
/// does not approve their own request applies; and a builder for the items of their own test runs, whatever the item names, unless the
/// workspace's policy says otherwise.</summary>
public static class InboxAssignments
{
    /// <summary>The group that every member who may decide approvals is in, as the approval rules name it.</summary>
    public const string DecidersGroup = "studio-deciders";

    /// <summary>The permission an item asks of the one who decides it.</summary>
    public static string PermissionFor(PendingItem item)
    {
        ArgumentNullException.ThrowIfNull(item);
        return item.Kind == PendingKind.Question ? "runs.answer" : "approvals.decide";
    }

    /// <summary>Whether a principal may decide an item.</summary>
    /// <param name="principal">The person.</param>
    /// <param name="item">The item.</param>
    /// <param name="run">The run it waits in, when Studio has its link.</param>
    /// <param name="ownTests">Whether the workspace lets a builder decide the items of their own tests.</param>
    public static bool MayDecide(Principal principal, PendingItem item, InboxRunFacts? run = null, bool ownTests = true)
    {
        ArgumentNullException.ThrowIfNull(principal);
        ArgumentNullException.ThrowIfNull(item);
        if (item.SeparateFrom is { } requester && SameSubject(requester, principal.Subject))
        {
            return false;
        }

        if (ownTests && IsOwnTest(principal, run))
        {
            return true;
        }

        if (!principal.Permissions.Contains(PermissionFor(item)))
        {
            return false;
        }

        return item.Assignees.Count == 0 || item.Assignees.Any(a => Names(a, principal));
    }

    /// <summary>Whether a run is a test the principal started: its items are answered in the test pane whatever they name.</summary>
    public static bool IsOwnTest(Principal principal, InboxRunFacts? run)
    {
        ArgumentNullException.ThrowIfNull(principal);
        return run is { Mode: RunMode.Test, StartedBy: { } starter } && SameSubject(starter, principal.Subject);
    }

    /// <summary>Whether an assignee names a principal: their subject, one of their groups, their role, or the deciders' group. A member carries
    /// their role as the group <c>role:&lt;role&gt;</c> (<see cref="Kernel.WorkspaceRoles.ToGroup"/>), which a role assignee, <c>role:&lt;role&gt;</c> or
    /// <c>group:role:&lt;role&gt;</c> as the components name it, matches by the role's wire name.</summary>
    public static bool Names(string assignee, Principal principal)
    {
        ArgumentNullException.ThrowIfNull(assignee);
        ArgumentNullException.ThrowIfNull(principal);
        if (SameSubject(assignee, principal.Subject))
        {
            return true;
        }

        var group = assignee.StartsWith("group:", StringComparison.Ordinal) ? assignee[6..] : assignee;
        if (group == DecidersGroup || principal.Groups.Contains(group, StringComparer.Ordinal))
        {
            return true;
        }

        return group.StartsWith(Kernel.WorkspaceRoles.GroupPrefix, StringComparison.Ordinal)
               && Kernel.WorkspaceRoles.TryParse(group[Kernel.WorkspaceRoles.GroupPrefix.Length..], out var role)
               && principal.Groups.Contains(Kernel.WorkspaceRoles.ToGroup(role), StringComparer.Ordinal);
    }

    /// <summary>The assignees of an item who are not the principal: who else may decide it.</summary>
    public static IReadOnlyList<string> Others(PendingItem item, Principal principal)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(principal);
        return [.. item.Assignees.Where(a => !SameSubject(a, principal.Subject))];
    }

    /// <summary>Whether two subjects are the same person, with or without the <c>user:</c> kind.</summary>
    public static bool SameSubject(string a, string b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        static string Bare(string s) => s.StartsWith("user:", StringComparison.Ordinal) ? s[5..] : s;
        return string.Equals(Bare(a), Bare(b), StringComparison.Ordinal);
    }
}

/// <summary>A position in the inbox's one order, by when an item was raised and then by its identifier, so that a page follows the last item of
/// the one before whatever arrives meanwhile in any queue.</summary>
public static class InboxCursor
{
    /// <summary>The cursor after an item.</summary>
    public static string After(DateTimeOffset raisedAt, string id)
    {
        ArgumentNullException.ThrowIfNull(id);
        return Convert.ToBase64String(Encoding.UTF8.GetBytes($"{raisedAt.UtcTicks}\n{id}")).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>Reads a cursor; false when it is not one.</summary>
    public static bool TryRead(string? cursor, out DateTimeOffset raisedAt, out string id)
    {
        raisedAt = default;
        id = string.Empty;
        if (string.IsNullOrEmpty(cursor) || cursor.Length > 1024)
        {
            return false;
        }

        var body = cursor.Replace('-', '+').Replace('_', '/');
        body = body.PadRight(body.Length + ((4 - (body.Length % 4)) % 4), '=');
        Span<byte> bytes = stackalloc byte[body.Length];
        if (!Convert.TryFromBase64String(body, bytes, out var written))
        {
            return false;
        }

        var parts = Encoding.UTF8.GetString(bytes[..written]).Split('\n', 2);
        if (parts.Length != 2 || !long.TryParse(parts[0], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var ticks)
            || ticks < DateTimeOffset.MinValue.UtcTicks || ticks > DateTimeOffset.MaxValue.UtcTicks || parts[1].Length == 0)
        {
            return false;
        }

        raisedAt = new DateTimeOffset(ticks, TimeSpan.Zero);
        id = parts[1];
        return true;
    }

    /// <summary>Whether an item comes after a position in the order.</summary>
    public static bool IsAfter(DateTimeOffset raisedAt, string id, DateTimeOffset afterRaisedAt, string afterId) =>
        raisedAt > afterRaisedAt || (raisedAt == afterRaisedAt && string.CompareOrdinal(id, afterId) > 0);
}
