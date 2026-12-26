using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Prism.Studio.Apps.Projection;
using Prism.Studio.Planes;
using Prism.Studio.Telemetry;

namespace Prism.Studio.Apps.Streams;

/// <summary>Server-sent events (T3.4; L07, section 6): an <c>id</c> for an event that has one, its <c>event</c>, one line of <c>data</c>, a comment
/// every 15 seconds, no buffering and no compression, a flush for each event, and <c>reconnect</c> when the host stops.</summary>
public static class SseWriter
{
    /// <summary>The content type.</summary>
    public const string ContentType = "text/event-stream";

    /// <summary>How often a comment keeps a quiet stream open.</summary>
    public static readonly TimeSpan Heartbeat = TimeSpan.FromSeconds(15);

    /// <summary>Prepares a response for a stream: the content type, no caching, no buffering, no compression.</summary>
    public static void Start(HttpResponse response)
    {
        ArgumentNullException.ThrowIfNull(response);
        response.ContentType = ContentType;
        response.Headers.CacheControl = "no-cache, no-transform";
        response.Headers["X-Accel-Buffering"] = "no";
        response.HttpContext.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
    }

    /// <summary>The bytes of one event.</summary>
    public static string Frame(StudioEvent item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var text = new StringBuilder();
        if (!item.IsTransient)
        {
            text.Append("id: ").Append(item.Id).Append('\n');
        }

        // The data is JSON written on one line: a string's line breaks are escapes, never raw.
        text.Append("event: ").Append(item.Type).Append('\n').Append("data: ").Append(JsonSerializer.Serialize(item.Data)).Append("\n\n");
        return text.ToString();
    }

    /// <summary>Writes an event and flushes it.</summary>
    public static async Task WriteAsync(HttpResponse response, StudioEvent item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(response);
        await response.WriteAsync(Frame(item), ct);
        await response.Body.FlushAsync(ct);
    }

    /// <summary>Writes a comment that keeps the stream open, and flushes it.</summary>
    public static async Task CommentAsync(HttpResponse response, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(response);
        await response.WriteAsync(": keep-alive\n\n", ct);
        await response.Body.FlushAsync(ct);
    }

    /// <summary>Writes a stream of events with a comment whenever it is quiet for <see cref="Heartbeat"/>; when the host stops, <c>reconnect</c>.</summary>
    public static async Task StreamAsync(HttpResponse response, IAsyncEnumerable<StudioEvent> events, TimeProvider time, CancellationToken stopping, CancellationToken ct,
        TimeSpan? heartbeat = null)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(events);
        ArgumentNullException.ThrowIfNull(time);
        Start(response);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, stopping);
        await using var enumerator = events.GetAsyncEnumerator(linked.Token);
        var every = heartbeat ?? Heartbeat;
        Task<bool>? next = null;

        // prism.studio.streams.open and prism.studio.app.first_event.duration (design 09, section 4): from the request's own span when there is
        // one, else from the stream's start.
        var began = System.Diagnostics.Activity.Current is { } request ? new DateTimeOffset(request.StartTimeUtc, TimeSpan.Zero) : time.GetUtcNow();
        var first = true;
        StudioInstruments.StreamsOpen.Add(1);
        try
        {
            while (true)
            {
                next ??= enumerator.MoveNextAsync().AsTask();
                var beat = Task.Delay(every, time, linked.Token);
                if (await Task.WhenAny(next, beat) == beat)
                {
                    await CommentAsync(response, linked.Token);
                    continue;
                }

                if (!await next)
                {
                    return;
                }

                next = null;
                await WriteAsync(response, enumerator.Current, linked.Token);
                if (first)
                {
                    first = false;
                    StudioInstruments.AppFirstEvent.Record((time.GetUtcNow() - began).TotalSeconds);
                }
            }
        }
        catch (OperationCanceledException) when (stopping.IsCancellationRequested && !ct.IsCancellationRequested)
        {
            await WriteAsync(response, new StudioEvent(string.Empty, "reconnect", JsonSerializer.SerializeToElement(new { reason = "The server is restarting." })), CancellationToken.None);
        }
        finally
        {
            StudioInstruments.StreamsOpen.Add(-1);
        }
    }
}

/// <summary>The limits of open streams (L07, section 6): for one user, and for one instance.</summary>
public sealed class StreamLimits(int perUser = StreamLimits.DefaultPerUser, int perInstance = StreamLimits.DefaultPerInstance)
{
    /// <summary>Streams one user may hold open.</summary>
    public const int DefaultPerUser = 8;

    /// <summary>Streams one instance serves.</summary>
    public const int DefaultPerInstance = 2000;

    private readonly ConcurrentDictionary<string, int> _users = new(StringComparer.Ordinal);
    private int _total;

    /// <summary>Open streams of the instance.</summary>
    public int Open => Volatile.Read(ref _total);

    /// <summary>Takes a place for a user's stream; null, with the error, when a limit is reached. Dispose the place when the stream ends.</summary>
    public IDisposable? TryEnter(string user, out Error? refusal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(user);
        if (Interlocked.Increment(ref _total) > perInstance)
        {
            Interlocked.Decrement(ref _total);
            refusal = StudioErrors.Create(StudioErrors.RateLimited, "This server holds as many streams as it can; reconnect shortly.");
            return null;
        }

        if (_users.AddOrUpdate(user, 1, (_, n) => n + 1) > perUser)
        {
            Leave(user);
            refusal = StudioErrors.Create(StudioErrors.RateLimited, $"At most {perUser} streams may be open at once.");
            return null;
        }

        refusal = null;
        return new Place(this, user);
    }

    private void Leave(string user)
    {
        _users.AddOrUpdate(user, 0, (_, n) => Math.Max(0, n - 1));
        Interlocked.Decrement(ref _total);
    }

    private sealed class Place(StreamLimits limits, string user) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                limits.Leave(user);
            }
        }
    }
}

/// <summary>A client's stream of a run: a second, read-only projection, which emits and writes nothing else (L07, section 5).</summary>
public sealed class RunStreams(IAgentPlane agents, IEventProjector projector)
{
    /// <summary>The Studio events of a run for a principal, from after the event the client last had.</summary>
    public IAsyncEnumerable<StudioEvent> Open(Principal principal, RunId run, string? lastEventId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var context = new ProjectionContext
        {
            LastEventId = lastEventId,
            CanReadContent = principal.Kind != PrincipalKind.User || principal.Permissions.Contains("runs.read_content") || principal.Permissions.Contains("runs.start"),
            Outcome = async c => await agents.GetRunAsync(principal, run, c) is { } info ? new RunOutcome(info.Output, info.StructuredOutput, info.Cost) : null,
        };
        return projector.Project(agents.ReadEventsAsync(principal, run, 0, follow: true, includeTree: false, ct), context, ct);
    }
}
