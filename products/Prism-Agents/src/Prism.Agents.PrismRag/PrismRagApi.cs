using System.Net;
using System.Text.Json;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Serialization;
using Prism.Agents.Security;
using PrismRag.Client;
using PrismRag.Client.Generated.Models;

namespace Prism.Agents.PrismRag;

/// <summary>A passage as Prism-RAG's retrieval route ranked it (design 07, section 6.4).</summary>
internal sealed record RetrievedPassage(string Chunk, string Text, string Dataset, string Document, string DocumentName, IReadOnlyList<int> Pages, JsonElement? Positions,
    double Score, Uri? Url, IReadOnlyList<string> HeadingPath);

/// <summary>A dataset as the listing route gives it.</summary>
internal sealed record DatasetRow(string Id, string Name, string? Description, string? Language, long Documents, long Chunks);

/// <summary>A document as the listing route gives it.</summary>
internal sealed record DocumentRow(string Id, string Dataset, string Name, string Status, long SizeBytes, int Chunks, DateTimeOffset? CreatedAt, JsonElement? Metadata);

/// <summary>A chunk of a document in reading order.</summary>
internal sealed record ChunkRow(string Id, int Ordinal, string Text, IReadOnlyList<int> Pages, IReadOnlyList<string> HeadingPath);

/// <summary>A memory of the workspace.</summary>
internal sealed record MemoryRow(Guid Id, string Name);

/// <summary>An item of a memory.</summary>
internal sealed record MemoryItemRow(Guid Id, string Content, string Type, string? EndUser, string? AgentId, string? SessionId, double? Score);

/// <summary>A message to write to a memory.</summary>
internal sealed record MemoryMessage(string Role, string Content, string? AgentId, string? SessionId, string? EndUser);

/// <summary>A page of a listing and the cursor of the next; none on the last.</summary>
internal sealed record RowPage<T>(IReadOnlyList<T> Items, string? NextCursor);

/// <summary>The routes of Prism-RAG that the connection calls (<see cref="PrismRagContract"/>), through the generated client: each call is bounded
/// by its timeout, each answer is checked against the recorded contract (a missing required field is a clear error, an unknown one is
/// tolerated), and each failure is mapped to its cause: a timeout, a refusal (401, 403, 400, 404 of a route, the outbound guard) or an outage.</summary>
internal sealed class PrismRagApi(PrismRagClient client, TimeSpan timeout, TimeProvider time)
{
    public Task<IReadOnlyList<RetrievedPassage>> RetrieveAsync(RetrievalRequest request, CancellationToken ct) => CallAsync("POST /api/v1/retrieval", async c =>
    {
        var response = Required(await client.V1.Retrieval.PostAsync(request, cancellationToken: c), "RetrievalResponse");
        var chunks = Required(response.Chunks, "RetrievalResponse.chunks");
        return (IReadOnlyList<RetrievedPassage>)[.. chunks.Select(chunk => new RetrievedPassage(
            Required(chunk.Id, "RankedChunk.id"), Required(chunk.Text, "RankedChunk.text"), Required(chunk.Dataset, "RankedChunk.dataset"), Required(chunk.Document, "RankedChunk.document"),
            Required(chunk.DocumentName, "RankedChunk.documentName"), Pages(chunk.Pages), PrismRagRequests.Json(chunk.Positions), Required(chunk.Relevance, "RankedChunk.relevance"),
            Uri.TryCreate(chunk.SourceUrl, UriKind.Absolute, out var url) ? url : null, chunk.HeadingPath ?? []))];
    }, ct);

    public Task<RowPage<DatasetRow>> ListDatasetsAsync(string? search, string? cursor, int limit, CancellationToken ct) => CallAsync("GET /api/v1/datasets", async c =>
    {
        var page = Required(await client.V1.Datasets.GetAsync(r =>
        {
            r.QueryParameters.Search = search;
            r.QueryParameters.Cursor = cursor;
            r.QueryParameters.Limit = limit;
        }, c), "PageOfDatasetDto");
        return new RowPage<DatasetRow>([.. Required(page.Items, "PageOfDatasetDto.items").Select(d => new DatasetRow(Required(d.Id, "DatasetDto.id"), Required(d.Name, "DatasetDto.name"),
            d.Description, d.Language, d.Stats?.Documents ?? 0, d.Stats?.Chunks ?? 0))], page.NextCursor);
    }, ct);

    public Task<RowPage<DocumentRow>> ListDocumentsAsync(string dataset, string? search, string? status, string? cursor, int limit, CancellationToken ct) =>
        CallAsync("GET /api/v1/datasets/{datasetId}/documents", async c =>
        {
            var page = Required(await client.V1.Datasets[dataset].Documents.GetAsync(r =>
            {
                r.QueryParameters.Search = search;
                r.QueryParameters.Status = status;
                r.QueryParameters.Cursor = cursor;
                r.QueryParameters.Limit = limit;
            }, c), "PageOfDocumentDto");
            return new RowPage<DocumentRow>([.. Required(page.Items, "PageOfDocumentDto.items").Select(d => new DocumentRow(Required(d.Id, "DocumentDto.id"), d.DatasetId ?? dataset,
                Required(d.Name, "DocumentDto.name"), Required(d.Status, "DocumentDto.status"), d.SizeBytes ?? 0, d.Stats?.Chunks ?? 0, d.CreatedAt,
                d.Metadata is { } metadata ? Metadata(metadata.AdditionalData) : null))], page.NextCursor);
        }, ct);

    public Task<RowPage<ChunkRow>> ListChunksAsync(string dataset, string document, string? cursor, int limit, CancellationToken ct) =>
        CallAsync("GET /api/v1/datasets/{datasetId}/documents/{documentId}/chunks", async c =>
        {
            var page = Required(await client.V1.Datasets[dataset].Documents[document].Chunks.GetAsync(r =>
            {
                r.QueryParameters.Cursor = cursor;
                r.QueryParameters.Limit = limit;
                r.QueryParameters.Sort = "ordinal";
            }, c), "PageOfChunkView");
            return new RowPage<ChunkRow>([.. Required(page.Items, "PageOfChunkView.items").Select(k => new ChunkRow(Required(k.Id, "ChunkView.id"), Required(k.Ordinal, "ChunkView.ordinal"),
                Required(k.Text, "ChunkView.text"), Pages(k.Pages), k.HeadingPath ?? []))], page.NextCursor);
        }, ct);

    public Task<IReadOnlyList<MemoryRow>> ListMemoriesAsync(CancellationToken ct) => CallAsync("GET /api/v1/memories", async c =>
        (IReadOnlyList<MemoryRow>)[.. Required(await client.V1.Memories.GetAsync(cancellationToken: c), "MemoryDto[]")
            .Select(m => new MemoryRow(Required(m.Id, "MemoryDto.id"), Required(m.Name, "MemoryDto.name")))], ct);

    public Task<IReadOnlyList<MemoryItemRow>> SearchMemoryAsync(Guid memory, MemorySearchRequest request, CancellationToken ct) =>
        CallAsync("POST /api/v1/memories/{memoryId}/items/search", async c =>
            (IReadOnlyList<MemoryItemRow>)[.. Required(await client.V1.Memories[memory].Items.Search.PostAsync(request, cancellationToken: c), "MemoryItemDto[]").Select(Item)], ct);

    public Task<int> WriteMemoryAsync(Guid memory, IReadOnlyList<MemoryMessage> messages, CancellationToken ct) => CallAsync("POST /api/v1/memories/{memoryId}/messages", async c =>
    {
        var receipt = Required(await client.V1.Memories[memory].Messages.PostAsync(new WriteMemoryRequest
        {
            Messages = [.. messages.Select(m => new MemoryMessageInput { Role = m.Role, Content = m.Content, AgentId = m.AgentId, SessionId = m.SessionId, EndUser = m.EndUser })],
        }, cancellationToken: c), "MemoryWriteReceipt");
        return Required(receipt.Messages, "MemoryWriteReceipt.messages").Count;
    }, ct);

    public Task<RowPage<MemoryItemRow>> ListMemoryItemsAsync(Guid memory, string? cursor, CancellationToken ct) => CallAsync("GET /api/v1/memories/{memoryId}/items", async c =>
    {
        var page = Required(await client.V1.Memories[memory].Items.GetAsync(r =>
        {
            r.QueryParameters.Cursor = cursor;
            r.QueryParameters.Limit = 200;
        }, c), "PageOfMemoryItemDto");
        return new RowPage<MemoryItemRow>([.. Required(page.Items, "PageOfMemoryItemDto.items").Select(Item)], page.NextCursor);
    }, ct);

    public Task<bool> DeleteMemoryItemAsync(Guid memory, Guid item, CancellationToken ct) => CallAsync("DELETE /api/v1/memories/{memoryId}/items/{itemId}", async c =>
    {
        await client.V1.Memories[memory].Items[item].DeleteAsync(cancellationToken: c);
        return true;
    }, ct);

    private static MemoryItemRow Item(MemoryItemDto i) =>
        new(Required(i.Id, "MemoryItemDto.id"), Required(i.Content, "MemoryItemDto.content"), Required(i.Type, "MemoryItemDto.type"), i.EndUser, i.AgentId, i.SessionId, i.Score);

    // One call: bounded by its timeout, its failure mapped to its cause.
    private async Task<T> CallAsync<T>(string route, Func<CancellationToken, Task<T>> call, CancellationToken ct)
    {
        using var limit = new CancellationTokenSource(timeout, time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, limit.Token);
        try
        {
            return await call(linked.Token).WaitAsync(timeout, time, ct).ConfigureAwait(false);
        }
        catch (Exception failure) when (failure is TimeoutException || (failure is OperationCanceledException && !ct.IsCancellationRequested))
        {
            throw new KnowledgeUnavailableException(KnowledgeFailureCause.Timeout, $"Prism-RAG did not answer {route} within {timeout.TotalSeconds:0.###} seconds.", failure);
        }
        catch (OutboundBlockedException blocked)
        {
            throw new KnowledgeUnavailableException(KnowledgeFailureCause.Refused, $"The outbound guard refused the tenant's Prism-RAG address: {blocked.Message}", blocked);
        }
        catch (Problem problem)
        {
            throw Refusal(route, problem.ResponseStatusCode, problem.Describe(), problem);
        }
        catch (ApiException failure)
        {
            throw Refusal(route, failure.ResponseStatusCode, $"The request failed with {failure.ResponseStatusCode}.", failure);
        }
        catch (PrismRagContractException violation)
        {
            throw new KnowledgeUnavailableException(KnowledgeFailureCause.Unavailable, $"Prism-RAG's answer to {route} does not meet the recorded contract: {violation.Message}", violation);
        }
        catch (Exception failure) when (failure is HttpRequestException or IOException or JsonException or FormatException or InvalidOperationException && !ct.IsCancellationRequested)
        {
            throw failure is HttpRequestException { InnerException: OutboundBlockedException blocked }
                ? new KnowledgeUnavailableException(KnowledgeFailureCause.Refused, $"The outbound guard refused the tenant's Prism-RAG address: {blocked.Message}", blocked)
                : new KnowledgeUnavailableException(KnowledgeFailureCause.Unavailable, $"Prism-RAG could not be reached for {route}: {failure.GetType().Name}.", failure);
        }
    }

    private static KnowledgeUnavailableException Refusal(string route, int status, string detail, Exception failure) => status switch
    {
        (int)HttpStatusCode.Unauthorized or (int)HttpStatusCode.Forbidden or (int)HttpStatusCode.NotFound or (int)HttpStatusCode.BadRequest or (int)HttpStatusCode.Conflict
            => new KnowledgeUnavailableException(KnowledgeFailureCause.Refused, $"Prism-RAG refused {route} ({status}): {detail}", failure),
        _ => new KnowledgeUnavailableException(KnowledgeFailureCause.Unavailable, $"Prism-RAG failed {route} ({status}): {detail}", failure),
    };

    private static IReadOnlyList<int> Pages(List<int?>? pages) => pages is null ? [] : [.. pages.Where(p => p.HasValue).Select(p => p!.Value)];

    private static JsonElement? Metadata(IDictionary<string, object> data)
    {
        if (data.Count == 0)
        {
            return null;
        }

        var node = new UntypedObject(data.ToDictionary(p => p.Key, p => p.Value switch
        {
            UntypedNode untyped => untyped,
            bool b => new UntypedBoolean(b),
            int i => new UntypedLong(i),
            long l => new UntypedLong(l),
            double d => new UntypedDouble(d),
            decimal m => new UntypedDecimal(m),
            DateTimeOffset at => new UntypedString(at.ToString("O", System.Globalization.CultureInfo.InvariantCulture)),
            null => (UntypedNode)new UntypedNull(),
            _ => new UntypedString(Convert.ToString(p.Value, System.Globalization.CultureInfo.InvariantCulture)),
        }, StringComparer.Ordinal));
        return PrismRagRequests.Json(node);
    }

    private static T Required<T>(T? value, string field)
        where T : class => value ?? throw new PrismRagContractException($"the required field '{field}' is missing.");

    private static T Required<T>(T? value, string field)
        where T : struct => value ?? throw new PrismRagContractException($"the required field '{field}' is missing.");
}

/// <summary>An answer of Prism-RAG that the recorded contract does not allow.</summary>
internal sealed class PrismRagContractException(string message) : Exception(message);
