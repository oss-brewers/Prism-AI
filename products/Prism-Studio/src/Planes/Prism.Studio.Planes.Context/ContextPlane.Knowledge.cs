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
    public async ValueTask WriteMemoryAsync(Principal by, string binding, string memory, IReadOnlyList<ContextMemoryMessage> messages, CancellationToken ct)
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

        await PostAsync(by, bound, $"rag/v1/memories/{Uri.EscapeDataString(id)}/messages", new JsonObject { ["messages"] = written }, ContextCallKind.Write, ct);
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
