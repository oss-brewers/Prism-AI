using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Abstractions.Retrieval;

namespace PrismRag.Server.Mcp;

/// <summary>A page of a listing and the cursor of the next page; none on the last.</summary>
internal sealed record McpPage<T>(IReadOnlyList<T> Items, string? NextCursor);

/// <summary>A dataset as the tools describe it.</summary>
internal sealed record McpDataset(string Id, string Name, string? Description, string Language, long Documents, long Chunks);

/// <summary>A document as the tools describe it.</summary>
internal sealed record McpDocument(string Id, string Name, string Status, long SizeBytes, int Chunks, DateTimeOffset CreatedAt);

/// <summary>A passage as <c>retrieve</c> and <c>read_chunks</c> give it, with where it comes from.</summary>
internal sealed record McpChunk(string Id, string Text, string DocumentId, string DocumentName, string DatasetId, IReadOnlyList<int> Pages, IReadOnlyList<string> HeadingPath, Uri? SourceUrl)
{
    /// <summary>How well it answers the question, from 0 to 1; none for a chunk read in order.</summary>
    public double? Score { get; init; }

    /// <summary>Its place in its document's reading order; none for a retrieved chunk.</summary>
    public int? Ordinal { get; init; }
}

/// <summary>The chunks of a document in reading order.</summary>
internal sealed record McpChunkListing(string DocumentId, string DocumentName, int Total, IReadOnlyList<McpChunk> Chunks);

/// <summary>A document whose metadata matched, with how many of its chunks did.</summary>
internal sealed record McpDocumentMatch(string DocumentId, string Name, int Chunks);

/// <summary>A condition on a document's metadata.</summary>
/// <param name="Key">The metadata field.</param>
/// <param name="Operator">One of: =, ≠, contains, not contains, starts with, ends with, in, not in, &gt;, ≥, &lt;, ≤, is empty, is not empty.</param>
/// <param name="Value">The value compared with; a list for <c>in</c> and <c>not in</c>; none for the empty tests.</param>
internal sealed record McpCondition(
    [property: Description("The metadata field.")] string Key,
    [property: Description("The operator: =, ≠, contains, not contains, starts with, ends with, in, not in, >, ≥, <, ≤, is empty or is not empty.")] string Operator,
    [property: Description("The value compared with; a list for in and not in; none for is empty and is not empty.")] JsonElement? Value = null);

/// <summary>
/// The tools of Prism-RAG's MCP server (WP-8.8; product document 05, section 6): thin wrappers over the modules'
/// contracts, which confine every read to the caller's workspace and to the datasets the caller may read. A dataset or
/// document the caller may not read is answered as one that does not exist.
/// </summary>
[McpServerToolType]
internal sealed class McpTools
{
    private const string NotFound = "No such dataset or document exists, or you may not read it.";

    /// <summary><c>list_datasets</c>: the datasets the caller may read.</summary>
    [McpServerTool(Name = "list_datasets", Title = "List datasets", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The datasets you may read, newest first, a page at a time.")]
    public static async Task<McpPage<McpDataset>> ListDatasetsAsync(
        IKnowledgeBrowser browser,
        [Description("Part of a dataset's name to look for.")] string? name = null,
        [Description("The cursor of the next page, from the last answer.")] string? cursor = null,
        [Description("How many datasets, 1 to 100.")] int limit = 20,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(browser);
        var page = await browser.DatasetsAsync(name, cursor, limit, cancellationToken).ConfigureAwait(false);
        return new([.. page.Items.Select(dataset => new McpDataset(dataset.Id.ToString(), dataset.Name, dataset.Description, dataset.Language, dataset.Stats.Documents, dataset.Stats.Chunks))], page.NextCursor);
    }

    /// <summary><c>list_documents</c>: the documents of a dataset, with their status.</summary>
    [McpServerTool(Name = "list_documents", Title = "List documents", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The documents of a dataset, newest first, with their status, a page at a time.")]
    public static async Task<McpPage<McpDocument>> ListDocumentsAsync(
        IKnowledgeBrowser browser,
        [Description("The dataset's id.")] string datasetId,
        [Description("Part of a document's name to look for.")] string? name = null,
        [Description("Only documents of this status: pending, queued, running, succeeded, failed or cancelled.")] string? status = null,
        [Description("The cursor of the next page, from the last answer.")] string? cursor = null,
        [Description("How many documents, 1 to 100.")] int limit = 20,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(browser);
        if (!DatasetId.TryParse(datasetId, out var dataset))
        {
            throw new McpException(NotFound);
        }

        var page = await browser.DocumentsAsync(dataset, name, status, cursor, limit, cancellationToken).ConfigureAwait(false);
        return page.IsSuccess
            ? new([.. page.Value.Items.Select(document => new McpDocument(document.Id.ToString(), document.Name, document.Status, document.SizeBytes, document.Stats.Chunks, document.CreatedAt))], page.Value.NextCursor)
            : throw new McpException(page.Error.Kind == SharedKernel.ErrorKind.NotFound ? NotFound : Describe(page.Error));
    }

    /// <summary><c>retrieve</c>: the passages that answer a question, best first.</summary>
    [McpServerTool(Name = "retrieve", Title = "Retrieve passages", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The passages of the datasets that best answer a question, best first, each with its document, pages and score.")]
    public static async Task<IReadOnlyList<McpChunk>> RetrieveAsync(
        IRetrievalService retrieval,
        IDatasetCatalog catalog,
        [Description("The question.")] string question,
        [Description("The ids of the datasets to search.")] IReadOnlyList<string> datasetIds,
        [Description("Only these documents of the datasets.")] IReadOnlyList<string>? documentIds = null,
        [Description("How many passages, 1 to 50.")] int topN = 8,
        [Description("The least similarity a passage has, from 0 to 1.")] double? similarityThreshold = null,
        [Description("How much the keywords weigh against the meaning, from 0 to 1.")] double? keywordWeight = null,
        [Description("The rerank model, as a model target (route:<name> or connection/model), when the passages are reranked.")] string? rerankModel = null,
        [Description("Conditions on the documents' metadata that the passages' documents meet.")] IReadOnlyList<McpCondition>? metadataConditions = null,
        [Description("How the metadata conditions combine: and or or.")] string metadataLogic = "and",
        [Description("Languages the question is also searched in, such as English or German.")] IReadOnlyList<string>? crossLanguages = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(retrieval);
        var datasets = await ReadableAsync(catalog, datasetIds, cancellationToken).ConfigureAwait(false);
        var defaults = RetrievalSettings.Default;
        var settings = defaults with
        {
            TopN = Math.Clamp(topN, 1, 50),
            SimilarityThreshold = Math.Clamp(similarityThreshold ?? defaults.SimilarityThreshold, 0, 1),
            KeywordWeight = Math.Clamp(keywordWeight ?? defaults.KeywordWeight, 0, 1),
            RerankModel = string.IsNullOrWhiteSpace(rerankModel) ? null : rerankModel.Trim(),
            CrossLanguages = crossLanguages is { Count: > 0 } ? crossLanguages : null,
            MetadataFilter = metadataConditions is { Count: > 0 }
                ? new MetadataFilterSettings("manual", [.. metadataConditions.Select(condition => new MetadataCondition(condition.Key, condition.Operator, condition.Value))], metadataLogic)
                : null,
        };
        if (settings.MetadataFilter?.Problem() is { } problem)
        {
            throw new McpException($"The metadata conditions are not valid: {problem}");
        }

        var documents = documentIds is { Count: > 0 } ? documentIds.Select(id => DocumentId.TryParse(id, out var document) ? document : throw new McpException(NotFound)).ToList() : null;
        var found = await retrieval.RetrieveAsync(new RetrievalRequest(question ?? string.Empty, datasets) { Documents = documents, Settings = settings }, cancellationToken).ConfigureAwait(false);
        return found.IsSuccess
            ? [.. found.Value.Chunks.Select(chunk => Chunk(chunk) with { Score = Math.Round(chunk.Relevance, 4) })]
            : throw new McpException(Describe(found.Error));
    }

    /// <summary><c>read_chunks</c>: chunks of a document in reading order.</summary>
    [McpServerTool(Name = "read_chunks", Title = "Read chunks", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("Chunks of a document in reading order: those named, or a range from a position, with neighbours on each side.")]
    public static async Task<McpChunkListing> ReadChunksAsync(
        IKnowledgeBrowser browser,
        IChunkReader reader,
        IChunkStore store,
        [Description("The document's id.")] string documentId,
        [Description("The ids of the chunks to read; when none are named, the range from offset is read.")] IReadOnlyList<string>? chunkIds = null,
        [Description("The position in reading order the range starts at, from 0.")] int offset = 0,
        [Description("How many chunks the range holds, 1 to 50.")] int count = 10,
        [Description("How many chunks to add on each side of each, 0 to 5.")] int neighbours = 0,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(store);
        if (!DocumentId.TryParse(documentId, out var document) || await browser.DatasetOfAsync(document, cancellationToken).ConfigureAwait(false) is not { } dataset)
        {
            throw new McpException(NotFound);
        }

        var ids = chunkIds is { Count: > 0 }
            ? chunkIds
            : (await store.ListAsync(dataset, document, search: null, available: null, Math.Max(0, offset), Math.Clamp(count, 1, 50), cancellationToken).ConfigureAwait(false) ?? []).Select(chunk => chunk.Id).ToList();
        if (ids.Count == 0)
        {
            return new(document.ToString(), string.Empty, 0, []);
        }

        var listing = await reader.ListAsync(new ChunkScope([dataset]) { Documents = [document] }, document, ids, Math.Clamp(neighbours, 0, 5), cancellationToken).ConfigureAwait(false);
        return listing.IsSuccess
            ? new(listing.Value.Document.ToString(), listing.Value.DocumentName, listing.Value.Total, [.. listing.Value.Chunks.Select(hit => Chunk(hit.Chunk) with { Ordinal = hit.Ordinal })])
            : throw new McpException(Describe(listing.Error));
    }

    /// <summary><c>search_metadata</c>: the documents whose metadata meets conditions.</summary>
    [McpServerTool(Name = "search_metadata", Title = "Search metadata", ReadOnly = true, Idempotent = true, OpenWorld = false)]
    [Description("The documents of the datasets whose metadata meets the conditions, with how many of their chunks do.")]
    public static async Task<IReadOnlyList<McpDocumentMatch>> SearchMetadataAsync(
        IChunkReader reader,
        IDatasetCatalog catalog,
        [Description("The ids of the datasets to search.")] IReadOnlyList<string> datasetIds,
        [Description("The conditions on the documents' metadata.")] IReadOnlyList<McpCondition> conditions,
        [Description("How the conditions combine: and or or.")] string logic = "and",
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var datasets = await ReadableAsync(catalog, datasetIds, cancellationToken).ConfigureAwait(false);
        var filter = new MetadataFilterSettings("manual", [.. (conditions ?? []).Select(condition => new MetadataCondition(condition.Key, condition.Operator, condition.Value))], logic);
        if (filter.Problem() is { } problem)
        {
            throw new McpException($"The conditions are not valid: {problem}");
        }

        var found = await reader.SearchMetadataAsync(new ChunkScope(datasets), filter.Conditions!, filter.Logic, cancellationToken).ConfigureAwait(false);
        return found.IsSuccess
            ? [.. found.Value.Select(match => new McpDocumentMatch(match.Document.ToString(), match.Name, match.Chunks))]
            : throw new McpException(Describe(found.Error));
    }

    // The datasets named, each one the caller may read; one that is not is answered as one that does not exist.
    private static async Task<IReadOnlyList<DatasetId>> ReadableAsync(IDatasetCatalog catalog, IReadOnlyList<string>? ids, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        if (ids is not { Count: > 0 })
        {
            throw new McpException("Name at least one dataset.");
        }

        var parsed = ids.Select(id => DatasetId.TryParse(id, out var dataset) ? dataset : throw new McpException(NotFound)).Distinct().ToList();
        var readable = await catalog.ReadableAsync(parsed, cancellationToken).ConfigureAwait(false);
        return readable.Count == parsed.Count ? parsed : throw new McpException(NotFound);
    }

    // An error as the client reads it: what is wrong with each value of a validation error, or the error's message.
    private static string Describe(SharedKernel.Error error) =>
        error is SharedKernel.ValidationError invalid && invalid.Errors.Count > 0
            ? string.Join(" ", invalid.Errors.SelectMany(field => field.Value.Select(message => $"{field.Key}: {message}")))
            : error.Message;

    private static McpChunk Chunk(RankedChunk chunk) =>
        new(chunk.Id, chunk.Text, chunk.Document.ToString(), chunk.DocumentName, chunk.Dataset.ToString(), chunk.Pages, chunk.HeadingPath, chunk.SourceUrl);
}
