using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.AzureAISearch.Tests;

/// <summary>A request the fake service received.</summary>
/// <param name="Method">The method.</param>
/// <param name="Path">The path, without the query.</param>
/// <param name="Query">The query, without the leading question mark.</param>
/// <param name="Body">The body as JSON, or null.</param>
/// <param name="Headers">The request's headers.</param>
public sealed record ReceivedRequest(string Method, string Path, string Query, JsonObject? Body, IReadOnlyDictionary<string, string> Headers);

/// <summary>
/// A fake Azure AI Search service in the test process. It keeps index definitions as the service does (a PUT stores one, a
/// GET returns it), records every request, and answers searches, reads and indexing with what a test scripts. Every
/// request must carry the API version, as the service requires.
/// </summary>
public sealed class FakeSearchService : HttpMessageHandler
{
    private const char ByteOrderMark = (char)0xFEFF;

    private readonly ConcurrentDictionary<string, JsonObject> _indexes = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<ReceivedRequest> _requests = new();
    private readonly ConcurrentQueue<Func<ReceivedRequest, (HttpStatusCode, string)>> _searches = new();

    /// <summary>The API version every request must name.</summary>
    public string ApiVersion { get; init; } = "2025-09-01";

    /// <summary>Every request, in order.</summary>
    public IReadOnlyList<ReceivedRequest> Requests => [.. _requests];

    /// <summary>The searches (POST .../docs/search), in order.</summary>
    public IReadOnlyList<ReceivedRequest> Searches => [.. _requests.Where(request => request.Path.EndsWith("/docs/search", StringComparison.Ordinal))];

    /// <summary>The indexing requests (POST .../docs/index), in order.</summary>
    public IReadOnlyList<ReceivedRequest> Indexing => [.. _requests.Where(request => request.Path.EndsWith("/docs/index", StringComparison.Ordinal))];

    /// <summary>What a read of one document answers; 404 unless set.</summary>
    public Func<ReceivedRequest, (HttpStatusCode Status, string Body)> Lookup { get; set; } = _ => (HttpStatusCode.NotFound, "{\"error\":{\"code\":\"\",\"message\":\"Not found\"}}");

    /// <summary>What an indexing request answers; every action succeeds unless set.</summary>
    public Func<ReceivedRequest, (HttpStatusCode Status, string Body)> Index { get; set; } = request =>
        (HttpStatusCode.OK, new JsonObject { ["value"] = new JsonArray([.. request.Body!["value"]!.AsArray().Select(action => (JsonNode)new JsonObject { ["key"] = action![AzureSearchLayout.KeyField]!.GetValue<string>(), ["status"] = true, ["statusCode"] = 200 })]) }.ToJsonString());

    /// <summary>What any other request answers, before the fake's own handling; null to let the fake answer.</summary>
    public Func<ReceivedRequest, (HttpStatusCode Status, string Body)?> Override { get; set; } = _ => null;

    /// <summary>How long the fake waits before it answers, as a slow service does.</summary>
    public TimeSpan Delay { get; set; }

    /// <summary>The definitions of the indexes, by name.</summary>
    public IReadOnlyDictionary<string, JsonObject> Indexes => _indexes;

    /// <summary>Scripts the answer of the next search.</summary>
    public void NextSearch(Func<ReceivedRequest, (HttpStatusCode, string)> answer) => _searches.Enqueue(answer);

    /// <summary>Scripts the next search to answer these documents, each with its score.</summary>
    public void NextSearch(params JsonObject[] documents) =>
        NextSearch(_ => (HttpStatusCode.OK, new JsonObject { ["value"] = new JsonArray([.. documents.Select(document => (JsonNode)document.DeepClone())]) }.ToJsonString()));

    /// <summary>The host's HTTP client factory with the plugin's client sent to this fake.</summary>
    public IHttpClientFactory Clients()
    {
        var services = new ServiceCollection();
        services.AddHttpClient(SearchAzureAISearchPlugin.ClientName).ConfigurePrimaryHttpMessageHandler(() => this).ConfigureHttpClient(client => client.Timeout = Timeout.InfiniteTimeSpan);
        return services.BuildServiceProvider().GetRequiredService<IHttpClientFactory>();
    }

    /// <summary>Adds an index as the service would hold it, from a layout of the plugin.</summary>
    public void Holds(string name, CollectionSpec spec, AzureAISearchOptions options)
    {
        var definition = new AzureSearchLayout(spec.Name, spec.Fields).Definition(name, options);
        definition["@odata.context"] = "https://example.search.windows.net/$metadata#indexes/$entity";
        _indexes[name] = definition;
    }

    /// <inheritdoc />
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        await Task.Delay(Delay, cancellationToken);
        var body = request.Content is null ? null : JsonNode.Parse(await request.Content.ReadAsStringAsync(cancellationToken)) as JsonObject;
        var headers = request.Headers.Concat(request.Content?.Headers ?? Enumerable.Empty<KeyValuePair<string, IEnumerable<string>>>())
            .ToDictionary(header => header.Key, header => string.Join(",", header.Value), StringComparer.OrdinalIgnoreCase);
        var uri = request.RequestUri!;
        var received = new ReceivedRequest(request.Method.Method, Uri.UnescapeDataString(uri.AbsolutePath), Uri.UnescapeDataString(uri.Query.TrimStart('?')), body, headers);
        _requests.Enqueue(received);

        if (!received.Query.Split('&').Contains($"api-version={ApiVersion}"))
        {
            return Answer(HttpStatusCode.BadRequest, "{\"error\":{\"code\":\"\",\"message\":\"The api-version query parameter is missing or wrong.\"}}");
        }

        if (Override(received) is { } overridden)
        {
            return Answer(overridden.Status, overridden.Body);
        }

        var path = received.Path.TrimStart('/');
        var segments = path.Split('/');
        if (path == "servicestats")
        {
            return Answer(HttpStatusCode.OK, "{\"counters\":{}}");
        }

        if (segments is ["indexes", var index])
        {
            switch (received.Method)
            {
                case "GET":
                    return _indexes.TryGetValue(index, out var definition) ? Answer(HttpStatusCode.OK, definition.ToJsonString()) : NotFound();
                case "PUT":
                    var stored = body!.DeepClone().AsObject();
                    var created = !_indexes.ContainsKey(index);
                    stored["@odata.context"] = "https://example.search.windows.net/$metadata#indexes/$entity";
                    _indexes[index] = stored;
                    return Answer(created ? HttpStatusCode.Created : HttpStatusCode.OK, stored.ToJsonString());
                case "DELETE":
                    return _indexes.TryRemove(index, out _) ? Answer(HttpStatusCode.NoContent, string.Empty) : NotFound();
            }
        }

        if (segments is ["indexes", var indexed, "docs", ..] && !_indexes.ContainsKey(indexed))
        {
            return NotFound();
        }

        return segments switch
        {
            ["indexes", _, "docs", "search"] => _searches.TryDequeue(out var answer)
                ? Answer(answer(received))
                : Answer(HttpStatusCode.OK, "{\"value\":[]}"),
            ["indexes", _, "docs", "index"] => Answer(Index(received)),
            ["indexes", _, "docs", "$count"] => Answer(HttpStatusCode.OK, ByteOrderMark + "42"),
            ["indexes", _, "docs", _] => Answer(Lookup(received)),
            _ => NotFound(),
        };
    }

    private static HttpResponseMessage NotFound() => Answer(HttpStatusCode.NotFound, "{\"error\":{\"code\":\"\",\"message\":\"No such resource.\"}}");

    private static HttpResponseMessage Answer((HttpStatusCode Status, string Body) answer) => Answer(answer.Status, answer.Body);

    private static HttpResponseMessage Answer(HttpStatusCode status, string body) =>
        new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
}
