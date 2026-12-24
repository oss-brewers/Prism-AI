using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Agents.Security;

namespace Prism.Agents.PrismRag.Tests;

/// <summary>A request the fake received: what the connection sent, headers included, so a test can see the identity and the workspace.</summary>
internal sealed record FakeRequest(string Method, string Path, string Query, string? Authorization, string? Workspace, JsonNode? Body, string? Operation, Uri Address);

/// <summary>A document of the fake, with its chunks.</summary>
internal sealed record FakeDocument(string Id, string Dataset, string Name, IReadOnlyList<FakeChunk> Chunks)
{
    public JsonObject? Metadata { get; init; }

    public string Status { get; init; } = "succeeded";
}

/// <summary>A chunk of a fake document; its score is what retrieval ranks it by.</summary>
internal sealed record FakeChunk(string Id, string Text, double Score = 0.5)
{
    public IReadOnlyList<int> Pages { get; init; } = [1];
}

/// <summary>An item of a fake memory.</summary>
internal sealed record FakeMemoryItem(Guid Id, Guid Memory, string Content, string? EndUser, string? AgentId, string? SessionId);

/// <summary>An in-process fake of Prism-RAG's REST API that honours the recorded contract (<see cref="PrismRagContract"/>): it serves the
/// routes the connection calls from its own state, as the identity the bearer names may see them, answers with values that meet the contract's
/// schemas, and records each request with every way it breaks the contract. It stands behind the outbound guard: every client it makes is
/// "through the guard". Faults are injected per test: a status, a dropped connection, a hang until the call is cancelled, a change to an answer.</summary>
internal sealed class FakePrismRag : IGuardedHttpClientFactory
{
    private readonly object _gate = new();
    private TaskCompletionSource _received = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public OutboundHttpOptions Options { get; } = new();

    public ConcurrentQueue<FakeRequest> Requests { get; } = new();

    /// <summary>Every way a request broke the contract; empty when each met it.</summary>
    public ConcurrentQueue<string> Violations { get; } = new();

    public Dictionary<string, (string Name, string? Description)> Datasets { get; } = new(StringComparer.Ordinal);

    public List<FakeDocument> Documents { get; } = [];

    /// <summary>The datasets each bearer may read; a bearer not listed is refused with 401.</summary>
    public Dictionary<string, HashSet<string>> Readable { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, Guid> Memories { get; } = new(StringComparer.Ordinal);

    public List<FakeMemoryItem> MemoryItems { get; } = [];

    public ConcurrentQueue<(Guid Memory, JsonObject Message)> WrittenMessages { get; } = new();

    /// <summary>A status every request is answered with, as a problem document.</summary>
    public HttpStatusCode? FailWith { get; set; }

    /// <summary>Whether every request fails as a dropped connection.</summary>
    public bool Unreachable { get; set; }

    /// <summary>Whether every request waits until it is cancelled.</summary>
    public bool Hang { get; set; }

    /// <summary>A change to every answer before it is sent, such as a field dropped or added.</summary>
    public Action<string, JsonNode>? Tamper { get; set; }

    /// <summary>Completes when the next request arrives.</summary>
    public Task Received
    {
        get
        {
            lock (_gate)
            {
                return _received.Task;
            }
        }
    }

    public static FakePrismRag Standard()
    {
        var fake = new FakePrismRag();
        fake.Datasets["policies"] = ("Policies", "The company's policies.");
        fake.Datasets["contracts"] = ("Contracts", null);
        fake.Datasets["secret"] = ("Board minutes", null);
        fake.Documents.Add(new FakeDocument("doc-refunds", "policies", "Refund policy.pdf",
            [new FakeChunk("c-refund-1", "Refunds are paid within 30 days.", 0.9) { Pages = [2] }, new FakeChunk("c-refund-2", "Gifts are refunded as credit.", 0.7) { Pages = [3] }])
        {
            Metadata = new JsonObject { ["year"] = 2026, ["owner"] = "finance" },
        });
        fake.Documents.Add(new FakeDocument("doc-msa", "contracts", "Master agreement.docx", [new FakeChunk("c-msa-1", "The term is three years.", 0.8)])
        {
            Metadata = new JsonObject { ["year"] = 2024, ["owner"] = "legal" },
        });
        fake.Documents.Add(new FakeDocument("doc-board", "secret", "Board minutes.pdf", [new FakeChunk("c-board-1", "The merger is confidential.", 0.95)]));
        fake.Readable["user-token-ann"] = ["policies", "contracts"];
        fake.Readable["user-token-bob"] = ["contracts"];
        fake.Readable["tenant-key-acme"] = ["policies", "contracts", "secret"];
        fake.Readable["tenant-key-globex"] = ["policies"];
        fake.Memories["support-memory"] = Guid.Parse("018f0000-0000-7000-8000-000000000001");
        return fake;
    }

    public HttpClient CreateClient(string purpose) => new(new Handler(this), disposeHandler: true);

    public IReadOnlyList<FakeRequest> RequestsTo(string operation) => [.. Requests.Where(r => r.Operation == operation)];

    private async Task<HttpResponseMessage> AnswerAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var path = request.RequestUri!.AbsolutePath;
        var operation = ContractSchema.Operation(request.Method.Method, path);
        JsonNode? body = null;
        if (request.Content is not null)
        {
            var text = await request.Content.ReadAsStringAsync(ct);
            body = text.Length == 0 ? null : JsonNode.Parse(text);
        }

        var recorded = new FakeRequest(request.Method.Method, path, request.RequestUri.Query, request.Headers.Authorization?.ToString(),
            request.Headers.TryGetValues("X-Workspace-Id", out var workspace) ? workspace.Single() : null, body, operation, request.RequestUri);
        Requests.Enqueue(recorded);
        TaskCompletionSource received;
        lock (_gate)
        {
            received = _received;
            _received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        received.TrySetResult();
        if (operation is null)
        {
            Violations.Enqueue($"{request.Method} {path}: not an operation of the contract");
            return Problem(HttpStatusCode.NotFound, "route.not_found");
        }

        if (ContractSchema.RequestSchema(operation) is { } schema)
        {
            foreach (var problem in ContractSchema.Problems(body, schema, strict: true))
            {
                Violations.Enqueue($"{operation} request {problem}");
            }
        }

        if (Hang)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, ct);
        }

        if (Unreachable)
        {
            throw new HttpRequestException("The connection was refused.", null, null);
        }

        if (FailWith is { } status)
        {
            return Problem(status, status == HttpStatusCode.ServiceUnavailable ? "service.unavailable" : "auth.failed");
        }

        var bearer = recorded.Authorization is { } auth && auth.StartsWith("Bearer ", StringComparison.Ordinal) ? auth["Bearer ".Length..] : null;
        if (bearer is null || !Readable.TryGetValue(bearer, out var readable))
        {
            return Problem(HttpStatusCode.Unauthorized, "auth.unauthenticated");
        }

        var segments = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var (code, answer) = operation switch
        {
            "POST /api/v1/retrieval" => Retrieve(body!, readable),
            "GET /api/v1/datasets" => (HttpStatusCode.OK, Page([.. Datasets.Where(d => readable.Contains(d.Key)).Select(d => Dataset(d.Key))])),
            "GET /api/v1/datasets/{datasetId}/documents" => readable.Contains(segments[3])
                ? (HttpStatusCode.OK, Page([.. Documents.Where(d => d.Dataset == segments[3]).Select(Document)]))
                : (HttpStatusCode.NotFound, null),
            "GET /api/v1/datasets/{datasetId}/documents/{documentId}/chunks" => readable.Contains(segments[3])
                ? (HttpStatusCode.OK, Page([.. Documents.Where(d => d.Dataset == segments[3] && d.Id == segments[5]).SelectMany(d => d.Chunks).Select((c, i) => Chunk(c, i))]))
                : (HttpStatusCode.NotFound, null),
            "GET /api/v1/memories" => (HttpStatusCode.OK, new JsonArray([.. Memories.Select(m => (JsonNode)Memory(m.Key, m.Value))])),
            "POST /api/v1/memories/{memoryId}/items/search" => (HttpStatusCode.OK, Search(Guid.Parse(segments[3]), body!)),
            "POST /api/v1/memories/{memoryId}/messages" => (HttpStatusCode.Accepted, Write(Guid.Parse(segments[3]), body!)),
            "GET /api/v1/memories/{memoryId}/items" => (HttpStatusCode.OK, Page([.. MemoryItemsOf(Guid.Parse(segments[3])).Select(Item)])),
            "DELETE /api/v1/memories/{memoryId}/items/{itemId}" => Delete(Guid.Parse(segments[5])),
            _ => (HttpStatusCode.NotFound, (JsonNode?)null),
        };
        if (answer is null)
        {
            return code == HttpStatusCode.NoContent ? new HttpResponseMessage(code) : Problem(code, "not_found");
        }

        Tamper?.Invoke(operation, answer);
        return new HttpResponseMessage(code) { Content = new StringContent(answer.ToJsonString(), Encoding.UTF8, "application/json") };
    }

    private (HttpStatusCode, JsonNode?) Retrieve(JsonNode body, HashSet<string> readable)
    {
        var datasets = body["datasets"]!.AsArray().Select(d => d!.GetValue<string>()).ToList();
        if (datasets.Any(d => !readable.Contains(d)))
        {
            return (HttpStatusCode.NotFound, null);
        }

        var documents = body["documents"]?.AsArray().Select(d => d!.GetValue<string>()).ToHashSet();
        var top = body["settings"]?["topN"]?.GetValue<int>() ?? 8;
        var chunks = Documents.Where(d => datasets.Contains(d.Dataset) && (documents is null || documents.Contains(d.Id)))
            .SelectMany(d => d.Chunks.Select(c => (Document: d, Chunk: c)))
            .OrderByDescending(x => x.Chunk.Score)
            .Take(top)
            .Select(x =>
            {
                var o = ContractSchema.Sample("RankedChunk");
                o["id"] = x.Chunk.Id;
                o["kind"] = "text";
                o["text"] = x.Chunk.Text;
                o["document"] = x.Document.Id;
                o["documentName"] = x.Document.Name;
                o["dataset"] = x.Document.Dataset;
                o["pages"] = new JsonArray([.. x.Chunk.Pages.Select(p => (JsonNode)p)]);
                o["headingPath"] = new JsonArray();
                o["relevance"] = x.Chunk.Score;
                return (JsonNode)o;
            }).ToList();
        var response = ContractSchema.Sample("RetrievalResponse");
        response["chunks"] = new JsonArray([.. chunks]);
        response["documents"] = new JsonArray();
        response["total"] = chunks.Count;
        return (HttpStatusCode.OK, response);
    }

    private JsonNode Search(Guid memory, JsonNode body)
    {
        var endUser = body["endUser"]?.GetValue<string>();
        var agent = body["agentId"]?.GetValue<string>();
        var session = body["sessionId"]?.GetValue<string>();
        var query = body["query"]!.GetValue<string>();
        var top = body["topN"]?.GetValue<int>() ?? 5;
        var found = MemoryItemsOf(memory)
            .Where(i => (endUser is null || i.EndUser == endUser) && (agent is null || i.AgentId == agent) && (session is null || i.SessionId == session))
            .Where(i => query.Split(' ').Any(w => w.Length > 3 && i.Content.Contains(w.Trim('?', '.'), StringComparison.OrdinalIgnoreCase)))
            .Take(top)
            .Select(i =>
            {
                var o = Item(i);
                o["score"] = 0.8;
                return o;
            });
        return new JsonArray([.. found]);
    }

    private JsonNode Write(Guid memory, JsonNode body)
    {
        var ids = new JsonArray();
        foreach (var message in body["messages"]!.AsArray())
        {
            WrittenMessages.Enqueue((memory, message!.AsObject()));
            ids.Add(Guid.NewGuid().ToString());
        }

        return new JsonObject { ["memory"] = memory.ToString(), ["messages"] = ids };
    }

    private (HttpStatusCode, JsonNode?) Delete(Guid item)
    {
        lock (MemoryItems)
        {
            MemoryItems.RemoveAll(i => i.Id == item);
        }

        return (HttpStatusCode.NoContent, null);
    }

    private List<FakeMemoryItem> MemoryItemsOf(Guid memory)
    {
        lock (MemoryItems)
        {
            return [.. MemoryItems.Where(i => i.Memory == memory)];
        }
    }

    private JsonNode Dataset(string id)
    {
        var o = ContractSchema.Sample("DatasetDto");
        o["id"] = id;
        o["name"] = Datasets[id].Name;
        o["description"] = Datasets[id].Description;
        o["language"] = "en";
        var stats = ContractSchema.Sample("DatasetStats");
        stats["documents"] = Documents.Count(d => d.Dataset == id);
        stats["chunks"] = Documents.Where(d => d.Dataset == id).Sum(d => d.Chunks.Count);
        o["stats"] = stats;
        return o;
    }

    private static JsonNode Document(FakeDocument d)
    {
        var o = ContractSchema.Sample("DocumentDto");
        o["id"] = d.Id;
        o["datasetId"] = d.Dataset;
        o["name"] = d.Name;
        o["status"] = d.Status;
        o["sizeBytes"] = 1024;
        var stats = ContractSchema.Sample("DocumentStats");
        stats["chunks"] = d.Chunks.Count;
        o["stats"] = stats;
        o["metadata"] = d.Metadata?.DeepClone();
        return o;
    }

    private static JsonNode Chunk(FakeChunk c, int ordinal)
    {
        var o = ContractSchema.Sample("ChunkView");
        o["id"] = c.Id;
        o["ordinal"] = ordinal;
        o["kind"] = "text";
        o["text"] = c.Text;
        o["pages"] = new JsonArray([.. c.Pages.Select(p => (JsonNode)p)]);
        o["headingPath"] = new JsonArray();
        o["available"] = true;
        return o;
    }

    private static JsonNode Memory(string name, Guid id)
    {
        var o = ContractSchema.Sample("MemoryDto");
        o["id"] = id.ToString();
        o["name"] = name;
        return o;
    }

    private static JsonObject Item(FakeMemoryItem i)
    {
        var o = ContractSchema.Sample("MemoryItemDto");
        o["id"] = i.Id.ToString();
        o["type"] = "semantic";
        o["content"] = i.Content;
        o["endUser"] = i.EndUser;
        o["agentId"] = i.AgentId;
        o["sessionId"] = i.SessionId;
        return o;
    }

    private static JsonObject Page(IReadOnlyList<JsonNode> items) => new() { ["items"] = new JsonArray([.. items]), ["nextCursor"] = null, ["total"] = null };

    private static HttpResponseMessage Problem(HttpStatusCode status, string code) => new(status)
    {
        Content = new StringContent(new JsonObject { ["title"] = "Refused.", ["status"] = (int)status, ["code"] = code }.ToJsonString(), Encoding.UTF8, "application/problem+json"),
    };

    private sealed class Handler(FakePrismRag fake) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => fake.AnswerAsync(request, cancellationToken);
    }
}
