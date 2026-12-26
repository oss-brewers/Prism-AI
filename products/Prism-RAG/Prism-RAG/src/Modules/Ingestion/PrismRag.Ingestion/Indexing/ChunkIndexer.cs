using PrismRag.Abstractions.Models;
using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Storage;
using PrismRag.Ingestion.Pipeline;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Indexing;

/// <summary>
/// The indexing of single chunks outside a run (WP-5.11): a manual change's records embedded as the indexer embeds a
/// document's chunks, and written to the document's active generation; and the parsed output of a parse stage, read back.
/// </summary>
internal sealed class ChunkIndexer(IDocumentLifecycle documents, ChunkEmbedder embedder, IModelResolver models, ISearchIndexProvider search, IBlobStore blobs, IndexingOptions options) : IChunkIndexer
{
    public string RecordId(string chunkId, int generation) => IndexRecordMapper.RecordId(chunkId, generation);

    public async Task<IReadOnlyList<float[]>> EmbedAsync(DocumentId document, IReadOnlyList<IndexRecord> records, string? model, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(records);
        var context = await documents.IndexContextAsync(document, cancellationToken).ConfigureAwait(false)
            ?? throw new PermanentPortException($"The document {document} does not exist.");
        return await EmbedAsync(await WithModelAsync(context, model, cancellationToken).ConfigureAwait(false), records, cancellationToken).ConfigureAwait(false);
    }

    public async Task<bool> WriteAsync(DocumentId document, IReadOnlyList<IndexRecord> records, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(records);
        var context = await documents.IndexContextAsync(document, cancellationToken).ConfigureAwait(false);
        if (context is not { ActiveGeneration: > 0 })
        {
            return false;
        }

        if (records.Count == 0)
        {
            return true;
        }

        var vectors = await EmbedAsync(context, records, cancellationToken).ConfigureAwait(false);
        var written = records.Select((record, index) => record with
        {
            Workspace = context.Workspace,
            Dataset = context.Dataset,
            Document = context.Document,
            Generation = context.ActiveGeneration,
            Vector = vectors[index],
            Fields = WithAccess(record.Fields, context.AclPrincipals),
        }).ToList();
        await search.GetIndex(CollectionName.Chunks(context.EmbeddingDimensions)).UpsertAsync(written, cancellationToken).ConfigureAwait(false);
        return true;
    }

    // A chunk written by hand carries its document's principals, as the indexer's do (FR-CON-011).
    private static Dictionary<string, object?> WithAccess(IReadOnlyDictionary<string, object?> fields, IReadOnlyList<string>? principals)
    {
        var copy = new Dictionary<string, object?>(fields, StringComparer.Ordinal);
        if (principals is null)
        {
            copy.Remove(IndexFields.AclPrincipals);
        }
        else
        {
            copy[IndexFields.AclPrincipals] = principals.ToArray();
        }

        return copy;
    }

    public async Task<ParsedDocument?> ReadParsedAsync(string stageResult, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stageResult);
        try
        {
            var content = await new StageResultStore(blobs).ReadAsync(BlobKey.Parse(stageResult), null, cancellationToken).ConfigureAwait(false);
            return ParsedDocumentSerializer.Deserialize(Encoding.UTF8.GetString(content));
        }
        catch (Exception exception) when (exception is StageResultException or FormatException or JsonException or ArgumentException)
        {
            return null;
        }
    }

    // The document's context with the model named in place of its dataset's, and that model's width.
    private async Task<DocumentIndexContext> WithModelAsync(DocumentIndexContext context, string? model, CancellationToken cancellationToken)
    {
        if (model is null || model == context.EmbeddingModel)
        {
            return context;
        }

        if (model is not { } reference || !ModelTarget.IsValid(reference))
        {
            throw new PermanentPortException($"'{model}' is not a model reference.");
        }

        try
        {
            var facts = await models.DescribeAsync(reference, ModelKind.Embedding, cancellationToken).ConfigureAwait(false);
            return context with { EmbeddingModel = reference, EmbeddingDimensions = facts.Dimensions.GetValueOrDefault() };
        }
        catch (ModelUnavailableException exception)
        {
            throw new PermanentPortException($"The embedding model {model} cannot be used: {exception.Message}", exception);
        }
    }

    private async Task<IReadOnlyList<float[]>> EmbedAsync(DocumentIndexContext context, IReadOnlyList<IndexRecord> records, CancellationToken cancellationToken)
    {
        if (records.Count == 0)
        {
            return [];
        }

        var session = await embedder.BeginAsync(context, context.Indexer, options.EmbeddingBatchSize, cancellationToken).ConfigureAwait(false);
        return (await session.EmbedAsync([.. records.Select(ChunkOf)], cancellationToken).ConfigureAwait(false)).Vectors;
    }

    // A record as the chunk the embedder reads it as: its text, its questions and its summary.
    private static Chunk ChunkOf(IndexRecord record) => new()
    {
        Id = record.Id,
        Kind = ChunkKind.Text,
        Ordinal = 0,
        Text = record.Fields.GetValueOrDefault(IndexFields.Text) switch
        {
            string text => text,
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString()!,
            _ => string.Empty,
        },
        Fields = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [IndexFields.Questions] = record.Fields.GetValueOrDefault(IndexFields.Questions),
            [IndexFields.Summary] = record.Fields.GetValueOrDefault(IndexFields.Summary),
        },
    };
}

/// <summary>
/// The manual changes of a document applied to its chunks, as an index rebuild applies them again (design document 05,
/// section 11, step 2): a deleted chunk is left out, an edited one takes the change, a disabled one is not searched, and
/// one added by hand joins the others.
/// </summary>
internal static class ChunkOverrideApplier
{
    /// <summary>The chunks with the changes applied, in reading order.</summary>
    public static List<Chunk> Apply(IReadOnlyList<Chunk> chunks, IReadOnlyList<ChunkOverrideDto> overrides)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        ArgumentNullException.ThrowIfNull(overrides);
        if (overrides.Count == 0)
        {
            return [.. chunks];
        }

        var byChunk = overrides.GroupBy(change => change.ChunkId, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.ToList(), StringComparer.Ordinal);
        var result = new List<Chunk>();
        foreach (var chunk in chunks)
        {
            if (!byChunk.TryGetValue(chunk.Id, out var changes))
            {
                result.Add(chunk);
                continue;
            }

            if (changes.Any(change => change.Kind == ChunkOverrideKinds.Delete))
            {
                continue;
            }

            var changed = chunk;
            foreach (var edit in changes.Where(change => change.Kind == ChunkOverrideKinds.Edit))
            {
                changed = Edited(changed, edit.Patch);
            }

            if (changes.Any(change => change.Kind == ChunkOverrideKinds.Disable))
            {
                changed = changed with { Fields = new Dictionary<string, object?>(changed.Fields, StringComparer.Ordinal) { ["searchable"] = false } };
            }

            result.Add(changed);
        }

        var last = chunks.Count == 0 ? 0 : chunks.Max(chunk => chunk.Ordinal);
        foreach (var added in overrides.Where(change => change.Kind == ChunkOverrideKinds.Add))
        {
            var text = added.Patch.Text ?? string.Empty;
            var chunk = Edited(new Chunk { Id = added.ChunkId, Kind = ChunkKind.Text, Ordinal = added.Patch.Ordinal ?? ++last, Text = text, TokenCount = TokenEstimate(text) }, added.Patch);
            result.Add(byChunk[added.ChunkId].Any(change => change.Kind == ChunkOverrideKinds.Disable)
                ? chunk with { Fields = new Dictionary<string, object?>(chunk.Fields, StringComparer.Ordinal) { ["searchable"] = false } }
                : chunk);
        }

        return [.. result.OrderBy(chunk => chunk.Ordinal)];
    }

    /// <summary>A rough count of a text's tokens, four characters each, for a chunk whose text was written by hand.</summary>
    public static int TokenEstimate(string text) => text.Length == 0 ? 0 : Math.Max(1, (text.Length + 3) / 4);

    private static Chunk Edited(Chunk chunk, ChunkPatch patch)
    {
        var fields = new Dictionary<string, object?>(chunk.Fields, StringComparer.Ordinal) { [IndexFields.IsManual] = true };
        if (patch.Keywords is { } keywords)
        {
            fields[IndexFields.Keywords] = keywords.ToArray();
        }

        if (patch.Questions is { } questions)
        {
            fields[IndexFields.Questions] = questions.ToArray();
        }

        if (patch.Tags is { } tags)
        {
            fields[IndexFields.Tags] = tags.ToArray();
        }

        return patch.Text is { } text && text != chunk.Text
            ? chunk with { Text = text, IndexText = null, TokenCount = TokenEstimate(text), Fields = fields }
            : chunk with { Fields = fields };
    }
}
