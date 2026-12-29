using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;

namespace Prism.Studio.Client.Streams;

/// <summary>An event of a stream (L09, section 4): its id when it has one, its name and its data, as JSON when it parses and as a JSON string
/// otherwise.</summary>
/// <param name="Id">The event's id, <c>&lt;sequence&gt;.&lt;index&gt;</c>; absent for a transient event.</param>
/// <param name="Event">The event's name, such as <c>run.completed</c>.</param>
/// <param name="Data">The data.</param>
public sealed record ServerEvent(string? Id, string Event, JsonElement Data)
{
    private static readonly HashSet<string> RunEnds = new(StringComparer.Ordinal) { "run.completed", "run.failed", "run.cancelled" };

    /// <summary>Whether the event ends a run.</summary>
    public bool EndsRun => RunEnds.Contains(Event);
}

/// <summary>How a stream is read.</summary>
public sealed record StreamOptions
{
    /// <summary>The attempts after a drop before giving up.</summary>
    public int MaxRetries { get; init; } = 8;

    /// <summary>The request that resumes the stream after a drop, given the last event's id; none ends the stream. By default a GET is repeated
    /// with <c>Last-Event-ID</c> and anything else is not resumed.</summary>
    public Func<string?, HttpRequestMessage?>? Reconnect { get; init; }

    /// <summary>Whether an event ends the stream; by default a run's end.</summary>
    public Func<ServerEvent, bool>? EndsOn { get; init; }

    /// <summary>Called with every event before it is answered, such as to learn the run's identifier.</summary>
    public Action<ServerEvent>? Observe { get; init; }

    /// <summary>For tests: the wait before a retry.</summary>
    public Func<TimeSpan, CancellationToken, Task>? Sleep { get; init; }

    /// <summary>For tests: the random source of the jitter, in [0, 1).</summary>
    public Func<double>? Random { get; init; }
}

/// <summary>A stream that could not be resumed: the last failure, after the retries the options allow.</summary>
public sealed class StreamInterruptedException : Exception
{
    /// <summary>A stream that ended without its end.</summary>
    public StreamInterruptedException()
        : base("The stream ended before the run did, and could not be resumed.")
    {
    }

    /// <summary>With a message.</summary>
    public StreamInterruptedException(string message)
        : base(message)
    {
    }

    /// <summary>With a message and the last failure.</summary>
    public StreamInterruptedException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>Reads server-sent events and resumes a dropped stream (L10, section 14, in C#, as the web client's <c>api/sse.ts</c>): parses by line
/// over a streamed UTF-8 decoder, keeps the last event's id, and after a drop or the server's <c>reconnect</c> event asks again with
/// <c>Last-Event-ID</c> after 0.5, 1, 2, 4 and then 8 seconds with jitter of a fifth either way. A request that is not a GET is never sent twice:
/// the options' <see cref="StreamOptions.Reconnect"/> says where to resume, usually the run's events. A refusal that Studio does not call
/// retryable ends the stream with its <see cref="StudioApiException"/>.</summary>
public static class StudioEventStream
{
    /// <summary>The waits before the first, second, third, fourth and later attempts.</summary>
    public static IReadOnlyList<TimeSpan> RetryDelays { get; } =
        [TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(4), TimeSpan.FromSeconds(8)];

    /// <summary>The wait before an attempt (from 0), with jitter of ±20 %.</summary>
    public static TimeSpan RetryDelay(int attempt, double random) =>
        TimeSpan.FromMilliseconds(Math.Round(RetryDelays[Math.Min(attempt, RetryDelays.Count - 1)].TotalMilliseconds * (0.8 + (0.4 * random))));

    /// <summary>Reads the events of a request to the stream's end.</summary>
    public static async IAsyncEnumerable<ServerEvent> ReadAsync(HttpClient http, Func<HttpRequestMessage> request, StreamOptions? options = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(request);
        options ??= new StreamOptions();
        var endsOn = options.EndsOn ?? (e => e.EndsRun);
        var sleep = options.Sleep ?? ((delay, token) => Task.Delay(delay, token));
        var random = options.Random ?? System.Random.Shared.NextDouble;
        var first = request();
        var isGet = first.Method == HttpMethod.Get;
        var resume = options.Reconnect ?? (last => isGet ? WithLastEventId(request(), last) : null);
        string? lastEventId = null;
        var next = first;
        var attempt = 0;
        while (next is not null)
        {
            Exception? failure = null;
            var delivered = 0;
            var outcome = Outcome.Dropped;
            HttpResponseMessage? response = null;
            try
            {
                response = await http.SendAsync(next, HttpCompletionOption.ResponseHeadersRead, ct);
            }
            catch (StudioApiException refused) when (!refused.Retryable)
            {
                throw;
            }
            catch (Exception error) when (error is HttpRequestException or StudioApiException or IOException && !ct.IsCancellationRequested)
            {
                failure = error;
            }
            finally
            {
                next.Dispose();
            }

            if (response is not null)
            {
                using (response)
                {
                    var parser = new EventStreamParser();
                    Stream? body = null;
                    StreamReader? reader = null;
                    try
                    {
                        body = await response.Content.ReadAsStreamAsync(ct);
                        reader = new StreamReader(body, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: false);
                    }
                    catch (Exception error) when (error is HttpRequestException or IOException && !ct.IsCancellationRequested)
                    {
                        failure = error;
                    }

                    var buffer = new char[4096];
                    while (reader is not null && outcome == Outcome.Dropped)
                    {
                        int read;
                        try
                        {
                            read = await reader.ReadAsync(buffer.AsMemory(), ct);
                        }
                        catch (Exception error) when (error is HttpRequestException or IOException && !ct.IsCancellationRequested)
                        {
                            failure = error;
                            break;
                        }

                        if (read == 0)
                        {
                            parser.End();
                        }
                        else
                        {
                            parser.Push(buffer.AsSpan(0, read));
                        }

                        while (parser.TryTake(out var e))
                        {
                            if (e.Event == "reconnect")
                            {
                                outcome = Outcome.Reconnect;
                                break;
                            }

                            delivered++;
                            if (e.Id is not null)
                            {
                                lastEventId = e.Id;
                            }

                            options.Observe?.Invoke(e);
                            yield return e;
                            if (endsOn(e))
                            {
                                outcome = Outcome.Ended;
                                break;
                            }
                        }

                        if (read == 0)
                        {
                            break;
                        }
                    }

                    reader?.Dispose();
                }
            }

            if (outcome == Outcome.Ended)
            {
                yield break;
            }

            // A connection that delivered something starts the delays again; one that delivered nothing counts as a failed attempt.
            if (delivered > 0 || outcome == Outcome.Reconnect)
            {
                attempt = 0;
            }

            if (attempt >= options.MaxRetries)
            {
                throw new StreamInterruptedException("The stream could not be resumed.", failure);
            }

            next = resume(lastEventId) ?? throw (failure is null ? new StreamInterruptedException() : new StreamInterruptedException("The stream failed before it could be resumed.", failure));

            await sleep(RetryDelay(attempt, random()), ct);
            attempt++;
        }
    }

    private static HttpRequestMessage WithLastEventId(HttpRequestMessage request, string? lastEventId)
    {
        if (lastEventId is not null)
        {
            request.Headers.Remove("Last-Event-ID");
            request.Headers.TryAddWithoutValidation("Last-Event-ID", lastEventId);
        }

        return request;
    }

    private enum Outcome
    {
        Dropped,
        Reconnect,
        Ended,
    }
}

/// <summary>An incremental parser of the event-stream format (WHATWG HTML, section 9.2.6). Fed decoded text in any pieces, it gives each complete
/// event; a piece may end in the middle of a line, or between the CR and the LF of one line ending.</summary>
public sealed class EventStreamParser
{
    private readonly StringBuilder _buffer = new();
    private readonly List<string> _data = [];
    private readonly Queue<ServerEvent> _ready = new();
    private string _event = string.Empty;
    private string? _id;

    /// <summary>The id of the last event that had one.</summary>
    public string? LastEventId { get; private set; }

    /// <summary>Adds decoded text.</summary>
    public void Push(ReadOnlySpan<char> text)
    {
        _buffer.Append(text);
        var start = 0;
        var content = _buffer.ToString();
        for (var i = 0; i < content.Length; i++)
        {
            var c = content[i];
            if (c is not ('\r' or '\n'))
            {
                continue;
            }

            if (c == '\r' && i == content.Length - 1)
            {
                break; // the first half of a CRLF, perhaps: wait for the next piece
            }

            Line(content[start..i]);
            if (c == '\r' && content[i + 1] == '\n')
            {
                i++;
            }

            start = i + 1;
        }

        _buffer.Clear().Append(content, start, content.Length - start);
    }

    /// <summary>At the end of the stream: a final line without its ending is read; an event without its blank line is dropped.</summary>
    public void End()
    {
        if (_buffer.Length > 0)
        {
            var rest = _buffer.ToString().TrimEnd('\r');
            _buffer.Clear();
            Line(rest);
        }

        _data.Clear();
        _event = string.Empty;
        _id = null;
    }

    /// <summary>Takes the next complete event.</summary>
    public bool TryTake(out ServerEvent e)
    {
        if (_ready.TryDequeue(out var found))
        {
            e = found;
            return true;
        }

        e = null!;
        return false;
    }

    private void Line(string line)
    {
        if (line.Length == 0)
        {
            Dispatch();
            return;
        }

        if (line[0] == ':')
        {
            return;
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
            case "data":
                _data.Add(value);
                break;
            case "event":
                _event = value;
                break;
            case "id" when !value.Contains('\0', StringComparison.Ordinal):
                _id = value;
                break;
            default:
                break;
        }
    }

    private void Dispatch()
    {
        var id = _id is { Length: > 0 } ? _id : null;
        if (id is not null)
        {
            LastEventId = id;
        }

        if (_data.Count == 0)
        {
            _event = string.Empty;
            _id = null;
            return;
        }

        var raw = string.Join('\n', _data);
        JsonElement data;
        try
        {
            data = JsonElement.Parse(raw);
        }
        catch (JsonException)
        {
            data = JsonSerializer.SerializeToElement(raw);
        }

        _ready.Enqueue(new ServerEvent(id, _event.Length > 0 ? _event : "message", data));
        _data.Clear();
        _event = string.Empty;
        _id = null;
    }
}
