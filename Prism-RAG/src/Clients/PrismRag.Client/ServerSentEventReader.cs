using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;

namespace PrismRag.Client;

/// <summary>One server-sent event.</summary>
/// <param name="Id">The event's id, from which a reconnect resumes; null when the event has none.</param>
/// <param name="Event">The event's type; <c>message</c> when the server names none.</param>
/// <param name="Data">The event's data, its lines joined with a line feed.</param>
public sealed record ServerEvent(string? Id, string Event, string Data);

/// <summary>
/// Reads the server-sent events of a stream: <c>id</c>, <c>event</c> and data over several lines. Comment lines, which
/// the server sends as heartbeats, are skipped.
/// </summary>
/// <param name="stream">The response body.</param>
public sealed class ServerSentEventReader(Stream stream)
{
    private SseParser<string>? _parser;

    /// <summary>The id of the last event read, to resume after it.</summary>
    public string? LastEventId => _parser?.LastEventId is { Length: > 0 } id ? id : null;

    /// <summary>The wait before reconnecting the server asked for with <c>retry:</c>, if it did.</summary>
    public TimeSpan? ReconnectionInterval => _parser?.ReconnectionInterval is { } interval && interval != Timeout.InfiniteTimeSpan ? interval : null;

    /// <summary>Reads the events until the stream ends.</summary>
    /// <param name="cancellationToken">Stops reading.</param>
    /// <returns>The events, in order.</returns>
    public async IAsyncEnumerable<ServerEvent> ReadAsync([EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        _parser = SseParser.Create(stream);
        await foreach (var item in _parser.EnumerateAsync(cancellationToken).ConfigureAwait(false))
        {
            yield return new ServerEvent(item.EventId is { Length: > 0 } id ? id : null, item.EventType, item.Data);
        }
    }
}
