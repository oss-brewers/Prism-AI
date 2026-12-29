using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prism.Studio.Planes.Context;

/// <summary>The members an agent's knowledge and memory read at run time (T10.5): retrieval as the run's principal with a pinned template, and a
/// memory's search and writes. Each is one call on Prism-RAG's API, a read that the transport tries again, or a write that it never repeats.</summary>
public sealed partial class ContextPlane
{
    /// <inheritdoc />
    public async ValueTask<ContextRetrieval> RetrieveAsync(Principal by, string binding, ContextRetrievalRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(request);
        if (request.Datasets.Count == 0)
        {
            return new ContextRetrieval([]);
        }

        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);
        var body = new JsonObject
        {
            ["question"] = request.Question,
            ["datasets"] = new JsonArray([.. request.Datasets.Select(d => (JsonNode)d)]),
        };
        if (request.Template is { } template)
        {
            body["template"] = template;
        }

        if (request.TopN is { } top)
        {
            body["settings"] = new JsonObject { ["topN"] = top };
        }

        Narrow(body, request.History, request.Documents);
        if (request.Offset is > 0 and var offset)
        {
            body["offset"] = offset;
        }

        var found = await PostAsync(by, bound, "rag/v1/retrieval", body, ContextCallKind.Read, ct);
        return new ContextRetrieval([.. Array(found, "chunks").Select(Passage).OfType<ContextPassage>()])
        {
            Strategy = Text(found, "strategy"),
            Answer = Text(found, "answer"),
        };
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<ContextMemoryItem>> SearchMemoryAsync(Principal by, string binding, string memory, ContextMemoryQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(query);
        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);
        var id = await MemoryIdAsync(by, bound, memory, ct);
        var body = new JsonObject { ["query"] = query.Query };
        if (query.TopN is { } top)
        {
            body["topN"] = Math.Clamp(top, 1, 50);
        }

        if (query.EndUser is { } user)
        {
            body["endUser"] = user;
        }

        if (query.Agent is { } agent)
        {
            body["agentId"] = agent;
        }

        var found = await PostAsync(by, bound, $"rag/v1/memories/{Uri.EscapeDataString(id)}/items/search", body, ContextCallKind.Read, ct);
        var items = found.ValueKind == JsonValueKind.Array ? found.EnumerateArray() : Array(found, "items");
        return [.. items.Where(i => Text(i, "id") is not null && Text(i, "content") is not null)
            .Select(i => new ContextMemoryItem(Text(i, "id")!, Text(i, "type") ?? "semantic", Text(i, "content")!))];
    }

    /// <inheritdoc />
    public ValueTask WriteMemoryAsync(Principal by, string binding, string memory, IReadOnlyList<ContextMemoryMessage> messages, CancellationToken ct) =>
        WriteMemoryAsync(by, binding, memory, messages, null, ct);

    /// <inheritdoc />
    public async ValueTask WriteMemoryAsync(Principal by, string binding, string memory, IReadOnlyList<ContextMemoryMessage> messages, string? idempotencyKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(messages);
        if (messages.Count == 0)
        {
            return;
        }

        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);
        var id = await MemoryIdAsync(by, bound, memory, ct);
        var written = new JsonArray();
        foreach (var m in messages)
        {
            var message = new JsonObject { ["role"] = m.Role, ["content"] = m.Content };
            if (m.Agent is { } agent)
            {
                message["agentId"] = agent;
            }

            if (m.Session is { } session)
            {
                message["sessionId"] = session;
            }

            if (m.EndUser is { } user)
            {
                message["endUser"] = user;
            }

            written.Add(message);
        }

        var text = new JsonObject { ["messages"] = written }.ToJsonString();
        using var response = await transport.SendAsync(by, bound, () =>
        {
            var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"rag/v1/memories/{Uri.EscapeDataString(id)}/messages", UriKind.Relative))
            {
                Content = new StringContent(text, System.Text.Encoding.UTF8, "application/json"),
            };

            // The effect's key (L05, section 5): a Prism-RAG that takes Idempotency-Key on this route answers a repeat with the first write's answer.
            if (idempotencyKey is { Length: > 0 })
            {
                request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
            }

            return request;
        }, ContextCallKind.Write, ct);
        await ContextTransport.EnsureAsync(response, ct);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ContextAnswerEvent> AnswerAsync(Principal by, string binding, ContextAnswerRequest request,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        ArgumentNullException.ThrowIfNull(request);
        var bound = await transport.ResolveAsync(by.Workspace, binding, ct);
        var body = new JsonObject
        {
            ["question"] = request.Question,
            ["datasets"] = new JsonArray([.. request.Datasets.Select(d => (JsonNode)d)]),
            ["stream"] = true,
        };
        if (request.Template is { } template)
        {
            body["template"] = template;
        }

        if (request.TopN is { } top)
        {
            body["settings"] = new JsonObject { ["topN"] = top };
        }

        Narrow(body, request.History, request.Documents);
        var text = body.ToJsonString();

        // A stream: no timeout, never tried again, read as it arrives (L06, section 7.2).
        using var response = await transport.SendAsync(by, bound, () =>
        {
            var message = new HttpRequestMessage(HttpMethod.Post, new Uri("rag/v1/answers", UriKind.Relative))
            {
                Content = new StringContent(text, System.Text.Encoding.UTF8, "application/json"),
            };
            message.Headers.Accept.ParseAdd("text/event-stream");
            return message;
        }, ContextCallKind.Stream, ct);
        await ContextTransport.EnsureAsync(response, ct);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var reader = new StreamReader(stream, System.Text.Encoding.UTF8);
        string? type = null;
        var data = new System.Text.StringBuilder();
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.Length == 0)
            {
                if (type is not null && data.Length > 0 && AnswerEvent(type, data.ToString()) is { } e)
                {
                    yield return e;
                    if (e.Type == ContextAnswerEvents.Completed)
                    {
                        yield break;
                    }
                }

                type = null;
                data.Clear();
            }
            else if (line.StartsWith("event:", StringComparison.Ordinal))
            {
                type = line[6..].Trim();
            }
            else if (line.StartsWith("data:", StringComparison.Ordinal))
            {
                data.Append(data.Length > 0 ? "\n" : string.Empty).Append(line[5..].TrimStart());
            }
        }

        throw new PlaneException(StudioErrors.Create(StudioErrors.ContextUnavailable, $"The answer of the context binding '{binding}' ended before it completed."));
    }

    // One event of an answer's stream; an error event is Prism-RAG's problem, thrown as its error.
    private static ContextAnswerEvent? AnswerEvent(string type, string data)
    {
        JsonElement parsed;
        try
        {
            parsed = JsonElement.Parse(data);
        }
        catch (JsonException)
        {
            return null;
        }

        if (type == "error")
        {
            var code = Text(parsed, "code");
            var detail = Text(parsed, "detail") ?? Text(parsed, "title") ?? "Prism-RAG could not answer.";
            throw new PlaneException(new Error(code ?? "studio.context.refused", detail, ErrorKind.Unprocessable)
            {
                Details = new Dictionary<string, string>(StringComparer.Ordinal) { ["component"] = "prism-rag", ["componentCode"] = code ?? "answer.failed" },
            });
        }

        return new ContextAnswerEvent(type, parsed);
    }

    // The history and the documents a retrieval or an answer is narrowed by.
    private static void Narrow(JsonObject body, IReadOnlyList<ContextTurn>? history, IReadOnlyList<string>? documents)
    {
        if (history is { Count: > 0 })
        {
            body["history"] = new JsonArray([.. history.Select(t => (JsonNode)new JsonObject { ["role"] = t.Role, ["text"] = t.Text })]);
        }

        if (documents is { Count: > 0 })
        {
            body["documents"] = new JsonArray([.. documents.Select(d => (JsonNode)d)]);
        }
    }

    // A memory is named in a plan by the identifier the publication stored, or by its name; a name is looked up among the tenant's memories.
    private async Task<string> MemoryIdAsync(Principal by, ContextBinding binding, string memory, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(memory);
        if (Guid.TryParse(memory, out _))
        {
            return memory;
        }

        var memories = await NamesAsync(by, binding, "rag/v1/memories", ct);
        return memories.TryGetValue(memory, out var id)
            ? id
            : throw new PlaneException(StudioErrors.Create(StudioErrors.NotFound, $"The context binding '{binding.Slug}' has no memory '{memory}'."));
    }

    private static ContextPassage? Passage(JsonElement chunk)
    {
        if (Text(chunk, "id") is not { } id || Text(chunk, "document") is not { } document || Text(chunk, "dataset") is not { } dataset)
        {
            return null;
        }

        return new ContextPassage(id, Text(chunk, "text") ?? string.Empty, dataset, document)
        {
            DocumentName = Text(chunk, "documentName"),
            Pages = [.. Array(chunk, "pages").Select(p => p.ValueKind == JsonValueKind.Number ? p.GetInt32()
                : int.TryParse(p.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : 0)],
            Positions = chunk.TryGetProperty("positions", out var positions) && positions.ValueKind is JsonValueKind.Object or JsonValueKind.Array ? positions.Clone() : null,
            Score = chunk.TryGetProperty("relevance", out var relevance) ? relevance.ValueKind == JsonValueKind.Number ? relevance.GetDouble()
                : double.TryParse(relevance.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var score) ? score : 0 : 0,
            Url = Text(chunk, "sourceUrl") is { } url && Uri.TryCreate(url, UriKind.Absolute, out var address) ? address : null,
            Ref = Text(chunk, "ref"),
        };
    }
}
