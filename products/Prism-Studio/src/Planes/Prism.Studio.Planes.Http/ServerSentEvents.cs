using System.Runtime.CompilerServices;
using System.Text;

namespace Prism.Studio.Planes.Http;

/// <summary>One frame of a stream of server-sent events: its <c>id</c>, <c>event</c> and <c>data</c> lines.</summary>
/// <param name="Id">The frame's identifier, which Prism-Agents and Prism AI Workflow make the event's sequence; null for a transient event.</param>
/// <param name="Event">The event's type; <c>message</c> when the frame names none.</param>
/// <param name="Data">The data lines, joined by line feeds.</param>
public sealed record SseFrame(string? Id, string Event, string Data);

/// <summary>Reads server-sent events (the WHATWG form): lines up to a blank line make a frame; a line that starts with a colon is a comment, such as
/// a keep-alive, and is skipped.</summary>
public static class ServerSentEvents
{
    /// <summary>The frames of a stream, as they arrive.</summary>
    public static async IAsyncEnumerable<SseFrame> ReadAsync(Stream stream, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
        string? id = null, type = null;
        var data = new StringBuilder();
        var any = false;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.Length == 0)
            {
                if (any)
                {
                    yield return new SseFrame(id, type ?? "message", data.ToString());
                }

                id = null;
                type = null;
                data.Clear();
                any = false;
                continue;
            }

            if (line[0] == ':')
            {
                continue;
            }

            var colon = line.IndexOf(':', StringComparison.Ordinal);
            var field = colon < 0 ? line : line[..colon];
            var value = colon < 0 ? string.Empty : line[(colon + 1)..];
            if (value.StartsWith(' '))
            {
                value = value[1..];
            }

            switch (field)
            {
                case "id":
                    id = value;
                    any = true;
                    break;
                case "event":
                    type = value;
                    any = true;
                    break;
                case "data":
                    if (data.Length > 0)
                    {
                        data.Append('\n');
                    }

                    data.Append(value);
                    any = true;
                    break;
            }
        }

        if (any)
        {
            yield return new SseFrame(id, type ?? "message", data.ToString());
        }
    }
}
