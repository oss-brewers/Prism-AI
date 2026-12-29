using System.Text;

namespace Prism.Studio.Apps;

/// <summary>The identifiers of the inbox (L09, section 3.4): a prefix that says which queue an item is in (<c>ag:</c> Prism-Agents' pending
/// items, <c>wf:</c> Prism AI Workflow's, <c>st:</c> Studio's own), then the run and the component's request, base64url-encoded so that the
/// identifier is one path segment whatever the component's request identifier holds.</summary>
public static class InboxIds
{
    /// <summary>The prefix of Prism-Agents' pending items.</summary>
    public const string Agents = "ag";

    /// <summary>The prefix of Prism AI Workflow's approval steps (T7.4).</summary>
    public const string Workflow = "wf";

    /// <summary>The inbox identifier of a component's pending item.</summary>
    public static string For(string queue, RunId run, string requestId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queue);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        return $"{queue}:{Convert.ToBase64String(Encoding.UTF8.GetBytes($"{run.Value}\n{requestId}")).TrimEnd('=').Replace('+', '-').Replace('/', '_')}";
    }

    /// <summary>Reads an inbox identifier; false when it is not one.</summary>
    public static bool TryRead(string? id, out string queue, out RunId run, out string requestId)
    {
        queue = requestId = string.Empty;
        run = default;
        var colon = id?.IndexOf(':', StringComparison.Ordinal) ?? -1;
        if (colon <= 0)
        {
            return false;
        }

        var body = id![(colon + 1)..].Replace('-', '+').Replace('_', '/');
        body = body.PadRight(body.Length + ((4 - (body.Length % 4)) % 4), '=');
        Span<byte> bytes = stackalloc byte[Math.Min(body.Length, 1024)];
        if (body.Length > 1024 || !Convert.TryFromBase64String(body, bytes, out var written))
        {
            return false;
        }

        var parts = Encoding.UTF8.GetString(bytes[..written]).Split('\n', 2);
        if (parts.Length != 2 || string.IsNullOrWhiteSpace(parts[0]) || parts[0].Length > 128 || parts[1].Length == 0)
        {
            return false;
        }

        queue = id[..colon];
        run = new RunId(parts[0]);
        requestId = parts[1];
        return true;
    }
}
