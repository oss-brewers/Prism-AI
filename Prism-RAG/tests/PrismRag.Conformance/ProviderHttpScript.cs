using System.Collections.Concurrent;
using System.Text;
using WireMock.Server;
using WireMock.Settings;
using WireMockRequest = WireMock.RequestBuilders.Request;
using WireMockResponse = WireMock.ResponseBuilders.Response;

namespace PrismRag.Conformance;

/// <summary>A request the scripted server received.</summary>
/// <param name="Method">The HTTP method.</param>
/// <param name="Path">The path, without the query.</param>
/// <param name="Body">The body as text.</param>
/// <param name="Headers">The headers, by name in any case.</param>
public sealed record ScriptedHttpRequest(string Method, string Path, string Body, IReadOnlyDictionary<string, string> Headers)
{
    /// <summary>The query string, with its leading '?', or empty.</summary>
    public string Query { get; init; } = string.Empty;
}

/// <summary>A response the scripted server gives.</summary>
/// <param name="Status">The status code.</param>
/// <param name="Body">The body.</param>
/// <param name="ContentType">Its media type.</param>
public sealed record ScriptedHttpResponse(int Status, string Body, string ContentType = "application/json")
{
    /// <summary>Headers to send with it, such as <c>Retry-After</c>.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; init; } = new Dictionary<string, string>();

    /// <summary>How long the server waits before it answers.</summary>
    public TimeSpan Delay { get; init; }
}

/// <summary>
/// A scripted HTTP server for the model kits (WireMock): each request takes the next scripted response for its path,
/// or a 500 when none is left, and every request is recorded. A fixture speaks its provider's wire protocol through it.
/// </summary>
public sealed class ProviderHttpScript : IDisposable
{
    private readonly WireMockServer _server;
    private readonly ConcurrentDictionary<string, ConcurrentQueue<ScriptedHttpResponse>> _responses = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<ScriptedHttpRequest> _requests = new();

    /// <summary>Starts a server on a free port of the loopback address.</summary>
    public ProviderHttpScript()
    {
        _server = WireMockServer.Start(new WireMockServerSettings { Port = 0, StartAdminInterface = false });
        // The callback is asynchronous, so that a delayed answer holds no thread of the server and delays no other request.
        _server.Given(WireMockRequest.Create().UsingAnyMethod()).RespondWith(WireMockResponse.Create().WithCallback(async message =>
        {
            if (message.AbsolutePath == WarmUpPath)
            {
                return (WireMock.IResponseMessage)new WireMock.ResponseMessage { StatusCode = 204 };
            }

            var headers = message.Headers?.ToDictionary(header => header.Key, header => string.Join(',', header.Value.ToArray()), StringComparer.OrdinalIgnoreCase)
                ?? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            _requests.Enqueue(new ScriptedHttpRequest(message.Method, message.AbsolutePath, message.Body ?? string.Empty, headers) { Query = Uri.TryCreate(message.Url, UriKind.Absolute, out var url) ? url.Query : string.Empty });
            var response = _responses.TryGetValue(message.AbsolutePath, out var queue) && queue.TryDequeue(out var next)
                ? next
                : new ScriptedHttpResponse(500, $"{{\"error\":{{\"message\":\"Nothing is scripted for {message.AbsolutePath}.\"}}}}");
            if (response.Delay > TimeSpan.Zero)
            {
                await Task.Delay(response.Delay).ConfigureAwait(false);
            }

            var answer = new WireMock.ResponseMessage
            {
                StatusCode = response.Status,
                BodyData = new WireMock.Util.BodyData { BodyAsString = response.Body, DetectedBodyType = WireMock.Types.BodyType.String, Encoding = Encoding.UTF8 },
            };
            answer.AddHeader("Content-Type", response.ContentType);
            foreach (var (name, value) in response.Headers)
            {
                answer.AddHeader(name, value);
            }

            return (WireMock.IResponseMessage)answer;
        }));

        // The server's first request takes seconds to answer while it warms up, which under load is longer than a
        // case's timeout; it answers one now, before any case runs.
        using var warmUp = new HttpClient { BaseAddress = Address, Timeout = TimeSpan.FromSeconds(60) };
        warmUp.GetAsync(new Uri(WarmUpPath, UriKind.Relative)).GetAwaiter().GetResult().Dispose();
    }

    /// <summary>The path of the request the server answers itself when it starts, which no case sees.</summary>
    public const string WarmUpPath = "/__warm-up";

    /// <summary>The server's base address, such as <c>http://127.0.0.1:52011</c>.</summary>
    public Uri Address => new(_server.Url!);

    /// <summary>Every request received, in order.</summary>
    public IReadOnlyList<ScriptedHttpRequest> Requests => [.. _requests];

    /// <summary>Queues a response for the next request to a path.</summary>
    public void Enqueue(string path, ScriptedHttpResponse response)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(response);
        _responses.GetOrAdd(path, _ => new ConcurrentQueue<ScriptedHttpResponse>()).Enqueue(response);
    }

    /// <summary>Forgets every scripted response and recorded request.</summary>
    public void Reset()
    {
        _responses.Clear();
        _requests.Clear();
    }

    /// <summary>A body of server-sent events, one <c>data:</c> line for each item.</summary>
    public static string EventStream(IEnumerable<string> data) => string.Concat(data.Select(item => $"data: {item}\n\n"));

    /// <inheritdoc />
    public void Dispose()
    {
        _server.Stop();
        _server.Dispose();
    }
}
