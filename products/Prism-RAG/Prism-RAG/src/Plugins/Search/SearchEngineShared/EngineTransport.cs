using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.Engines;

/// <summary>The settings both engine plugins share; each plugin's options class implements it.</summary>
internal interface ISearchEngineOptions
{
    /// <summary>The address of the engine's REST interface.</summary>
    Uri Endpoint { get; }

    /// <summary>The user of basic authentication, if the engine asks for it.</summary>
    string? Username { get; }

    /// <summary>The password of basic authentication.</summary>
    string? Password { get; }

    /// <summary>A file that holds the password, such as a mounted secret.</summary>
    string? PasswordFile { get; }

    /// <summary>The longest a call may take.</summary>
    TimeSpan Timeout { get; }

    /// <summary>What every index name starts with, before the collection's name.</summary>
    string IndexPrefix { get; }

    /// <summary>The primary shards of a new index.</summary>
    int Shards { get; }

    /// <summary>The replicas of each shard of a new index.</summary>
    int Replicas { get; }

    /// <summary>The languages whose text is analysed apart, as ISO 639 codes.</summary>
    IList<string> Languages { get; }

    /// <summary>The candidates the vector index considers for each nearest neighbour a search asks for.</summary>
    int NumCandidates { get; }

    /// <summary>The HNSW links of each node of a new index's vector graph.</summary>
    int HnswM { get; }

    /// <summary>The candidates considered while the vector graph is built.</summary>
    int HnswEfConstruction { get; }

    /// <summary>Whether a write waits until what it wrote can be searched.</summary>
    bool RefreshOnWrite { get; }

    /// <summary>How many records one bulk request writes.</summary>
    int WriteBatch { get; }
}

/// <summary>What sets Elasticsearch and OpenSearch apart: the vector field, the nearest-neighbour query and its score.</summary>
internal abstract class EngineDialect(ISearchEngineOptions options)
{
    /// <summary>The engine's name, for messages.</summary>
    public abstract string Name { get; }

    /// <summary>The plugin's settings.</summary>
    protected ISearchEngineOptions Options { get; } = options ?? throw new ArgumentNullException(nameof(options));

    /// <summary>The settings of a new index.</summary>
    public abstract JsonObject IndexSettings();

    /// <summary>The mapping of a dense vector field.</summary>
    public abstract JsonObject VectorMapping(FieldSpec field);

    /// <summary>Adds a nearest-neighbour query over the records the filter selects to a search body.</summary>
    public abstract void AddNearestNeighbours(JsonObject body, string field, ReadOnlyMemory<float> vector, int k, JsonNode filter);

    /// <summary>The similarity the port reports (cosine, dot product, or the negated Euclidean distance) from the engine's score.</summary>
    public abstract double Similarity(double score, VectorMetric metric);

    /// <summary>A vector as JSON.</summary>
    protected static JsonArray VectorArray(ReadOnlyMemory<float> vector)
    {
        var array = new JsonArray();
        foreach (var value in vector.Span)
        {
            array.Add(value);
        }

        return array;
    }
}

/// <summary>
/// The REST calls to the engine through an <see cref="HttpClient"/> of the host's factory, with basic authentication when
/// it is configured, and what a failure means: an unreachable or overloaded engine is transient, a refused credential an
/// authentication failure, a call that outlived its time a timeout, and anything else the engine refused permanent.
/// </summary>
internal sealed class EngineTransport(IHttpClientFactory clients, string clientName, ISearchEngineOptions options, string engine)
{
    private static readonly MediaTypeHeaderValue _json = new("application/json");
    private static readonly MediaTypeHeaderValue _ndjson = new("application/x-ndjson");

    private readonly AuthenticationHeaderValue? _authorization = Authorization(options);

    /// <summary>Sends a JSON body, or none, and returns the answer; null for a 404 when <paramref name="missingIsNull"/> is set.</summary>
    public Task<JsonNode?> SendAsync(HttpMethod method, string path, JsonNode? body, CancellationToken cancellationToken, bool missingIsNull = false) =>
        SendAsync(method, path, body?.ToJsonString(), _json, missingIsNull, cancellationToken);

    /// <summary>Sends lines of JSON, as the bulk and multi-search interfaces take them.</summary>
    public Task<JsonNode?> SendLinesAsync(string path, IEnumerable<JsonNode> lines, CancellationToken cancellationToken)
    {
        var text = new StringBuilder();
        foreach (var line in lines)
        {
            text.Append(line.ToJsonString()).Append('\n');
        }

        return SendAsync(HttpMethod.Post, path, text.ToString(), _ndjson, missingIsNull: false, cancellationToken);
    }

    private async Task<JsonNode?> SendAsync(HttpMethod method, string path, string? body, MediaTypeHeaderValue type, bool missingIsNull, CancellationToken cancellationToken)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(options.Timeout);
        using var request = new HttpRequestMessage(method, new Uri(options.Endpoint, path));
        request.Headers.Authorization = _authorization;
        if (body is not null)
        {
            request.Content = new StringContent(body, Encoding.UTF8);
            request.Content.Headers.ContentType = type;
        }

        try
        {
            var client = clients.CreateClient(clientName);
            using var response = await client.SendAsync(request, limit.Token).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(limit.Token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return text.Length == 0 ? null : JsonNode.Parse(text);
            }

            if (response.StatusCode == HttpStatusCode.NotFound && missingIsNull)
            {
                return null;
            }

            throw Failure(response.StatusCode, Reason(text));
        }
        catch (OperationCanceledException exception) when (!cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutPortException($"{engine} did not answer within {options.Timeout}.", exception);
        }
        catch (HttpRequestException exception)
        {
            throw new TransientPortException($"{engine} cannot be reached: {exception.Message}", exception);
        }
    }

    /// <summary>What a refused call means, by its status.</summary>
    public PortException Failure(HttpStatusCode status, string reason)
    {
        var message = $"{engine} refused the call ({(int)status}): {reason}";
        return status switch
        {
            HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden => new AuthenticationPortException(message),
            HttpStatusCode.TooManyRequests => new ThrottledPortException(message),
            HttpStatusCode.RequestTimeout or HttpStatusCode.GatewayTimeout => new TimeoutPortException(message),
            >= HttpStatusCode.InternalServerError => new TransientPortException(message),
            _ => new PermanentPortException(message),
        };
    }

    /// <summary>The type and reason of the error an engine answered with, or the answer itself.</summary>
    public static string Reason(string text)
    {
        try
        {
            if (JsonNode.Parse(text) is JsonObject answer && answer["error"] is { } error)
            {
                return error is JsonObject detail ? $"{detail["type"]}: {detail["reason"]}" : error.ToString();
            }
        }
        catch (JsonException)
        {
            // Not JSON: the text itself says what went wrong.
        }

        return text.Length > 500 ? text[..500] : text;
    }

    private static AuthenticationHeaderValue? Authorization(ISearchEngineOptions options)
    {
        var password = !string.IsNullOrEmpty(options.PasswordFile) ? File.ReadAllText(options.PasswordFile).Trim() : options.Password;
        return string.IsNullOrEmpty(options.Username)
            ? null
            : new AuthenticationHeaderValue("Basic", Convert.ToBase64String(Encoding.UTF8.GetBytes($"{options.Username}:{password}")));
    }
}
