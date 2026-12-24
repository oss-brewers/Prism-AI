using Microsoft.EntityFrameworkCore;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Application;

/// <summary>
/// The manual changes to a document's chunks (FR-CHK-003…007): an edit of a chunk's text, keywords, questions or tags,
/// which embeds it again and writes its record at once; a chunk added by hand; deletion and enabling or disabling, one by
/// one or in batches; the count of the changes a re-parse would drop; and the parsed output the chunks were made from.
/// Each change is made to the document's active generation and recorded in <c>chunk_overrides</c>, which an index rebuild
/// applies again.
/// </summary>
internal sealed class ChunkEditor(KnowledgeDbContext context, ISearchIndexProvider search, IChunkIndexer indexer, TimeProvider timeProvider)
{
    /// <summary>The most chunks one batch may name.</summary>
    public const int MaximumChunks = 500;

    /// <summary>The longest text of a chunk.</summary>
    public const int MaximumTextLength = 100_000;

    /// <summary>The most keywords, questions or tags a chunk may be given.</summary>
    public const int MaximumItems = 64;

    /// <summary>The longest keyword, question or tag.</summary>
    public const int MaximumItemLength = 500;

    private static readonly Error _noGeneration = Error.Conflict(ChunkErrorCodes.Conflict, "The document has no chunks yet: parse it first.");

    private static Error NotFound(string id) => Error.NotFound(ChunkErrorCodes.NotFound, $"The document has no chunk {id}.");

    /// <summary>Changes a chunk (FR-CHK-003, 005).</summary>
    public async Task<Result<ChunkView>> UpdateAsync(DatasetId dataset, DocumentId document, string chunkId, UpdateChunkRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var patch = CheckPatch(request.Text, request.Keywords, request.Questions, request.Tags);
        if (patch.IsFailure)
        {
            return patch.Error;
        }

        if (patch.Value == new ChunkPatch() && request.Available is null)
        {
            return new ValidationError([new("text", "Give the chunk's text, keywords, questions, tags or availability.")], ChunkErrorCodes.Invalid);
        }

        var target = await LocateAsync(dataset, document, cancellationToken).ConfigureAwait(false);
        if (target.IsFailure)
        {
            return target.Error;
        }

        var place = target.Value;
        var record = await place.Index.GetAsync(place.Scope, chunkId, FieldSelection.Default, cancellationToken).ConfigureAwait(false);
        if (record is null || record.Document != document || record.Generation != place.Generation)
        {
            return NotFound(chunkId);
        }

        var now = timeProvider.GetUtcNow();
        var own = ChunkIdOf(record);
        var available = request.Available is { } wanted ? wanted && place.Document.Enabled : IndexValues.Flag(record.Fields.GetValueOrDefault(IndexFields.Available)) != false;
        if (patch.Value != new ChunkPatch())
        {
            var changed = Apply(record, patch.Value, available, now);
            await indexer.WriteAsync(document, [changed], cancellationToken).ConfigureAwait(false);
            record = changed;
            await RecordEditAsync(place, own, patch.Value, now, cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await place.Index.PatchAsync(place.Scope, Filter.And(ChunkStore.Of(document, place.Generation), Filter.Eq(IndexFields.Id, record.Id)), new RecordPatch(new Dictionary<string, object?> { [IndexFields.Available] = available, [IndexFields.IsManual] = true }), cancellationToken).ConfigureAwait(false);
            record = record with { Fields = new Dictionary<string, object?>(record.Fields, StringComparer.Ordinal) { [IndexFields.Available] = available, [IndexFields.IsManual] = true } };
        }

        if (request.Available is { } availability)
        {
            await RecordAvailabilityAsync(place, own, availability, now, cancellationToken).ConfigureAwait(false);
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ChunkStore.View(record);
    }

    /// <summary>Adds a chunk to a document by hand (FR-CHK-004): its id comes from the document, its place and its text.</summary>
    public async Task<Result<ChunkView>> AddAsync(DatasetId dataset, DocumentId document, AddChunkRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.Text))
        {
            return new ValidationError([new("text", "A chunk has text.")], ChunkErrorCodes.Invalid);
        }

        if (request.Ordinal is < 0)
        {
            return new ValidationError([new("ordinal", "A chunk's place is zero or more.")], ChunkErrorCodes.Invalid);
        }

        var patch = CheckPatch(request.Text, request.Keywords, request.Questions, request.Tags);
        if (patch.IsFailure)
        {
            return patch.Error;
        }

        var target = await LocateAsync(dataset, document, cancellationToken).ConfigureAwait(false);
        if (target.IsFailure)
        {
            return target.Error;
        }

        var place = target.Value;
        var ordinal = request.Ordinal ?? await NextOrdinalAsync(place, cancellationToken).ConfigureAwait(false);
        var text = patch.Value.Text!;
        var own = Chunk.ComputeId(document, ChunkKind.Text, ordinal, text);
        var id = indexer.RecordId(own, place.Generation);
        if (await place.Index.GetAsync(place.Scope, id, FieldSelection.Default, cancellationToken).ConfigureAwait(false) is not null)
        {
            return Error.Conflict(ChunkErrorCodes.Conflict, "The document has a chunk of this text at this place already.");
        }

        var now = timeProvider.GetUtcNow();
        var fields = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            [IndexFields.Kind] = "text",
            [IndexFields.Ordinal] = ordinal,
            [IndexFields.Text] = text,
            [IndexFields.Title] = TitleOf(place.Document.Name),
            [IndexFields.Priority] = (double)place.Dataset.Priority,
            [IndexFields.Available] = place.Document.Enabled,
            [IndexFields.Pages] = Array.Empty<int>(),
            [IndexFields.HeadingPath] = Array.Empty<string>(),
            [IndexFields.TokenCount] = TokenEstimate(text),
            [IndexFields.Language] = place.Dataset.Language,
            [IndexFields.IsManual] = true,
            [IndexFields.ChunkId] = own,
            [IndexFields.UpdatedAt] = now,
            [IndexFields.Keywords] = (patch.Value.Keywords ?? []).ToArray(),
            [IndexFields.Questions] = (patch.Value.Questions ?? []).ToArray(),
            [IndexFields.Tags] = (patch.Value.Tags ?? []).ToArray(),
        };
        if (place.Document.Metadata.Count > 0)
        {
            fields[IndexFields.Metadata] = System.Text.Json.JsonSerializer.SerializeToElement(place.Document.Metadata);
        }

        var record = new IndexRecord { Id = id, Workspace = place.Document.WorkspaceId, Dataset = dataset, Document = document, Generation = place.Generation, Fields = fields };
        if (!await indexer.WriteAsync(document, [record], cancellationToken).ConfigureAwait(false))
        {
            return _noGeneration;
        }

        context.ChunkOverrides.Add(ChunkOverride.Create(new IdFactory(timeProvider).NewGuid(), place.Document.WorkspaceId, dataset, document, place.Generation, own, ChunkOverrideKinds.Add, patch.Value with { Ordinal = ordinal }, now));
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return ChunkStore.View(record);
    }

    /// <summary>Deletes, enables or disables chunks of a document (FR-CHK-004, 005), saying of each one it could not change why.</summary>
    public async Task<Result<ChunkBatchResponse>> BatchAsync(DatasetId dataset, DocumentId document, ChunkBatchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Action is not ("enable" or "disable" or "delete"))
        {
            return new ValidationError([new("action", "The action is enable, disable or delete.")], ChunkErrorCodes.Invalid);
        }

        if (request.ChunkIds is not { Count: > 0 and <= MaximumChunks })
        {
            return new ValidationError([new("chunkIds", $"Name one to {MaximumChunks} chunks.")], ChunkErrorCodes.Invalid);
        }

        var target = await LocateAsync(dataset, document, cancellationToken).ConfigureAwait(false);
        if (target.IsFailure)
        {
            return target.Error;
        }

        var place = target.Value;
        var wanted = request.ChunkIds.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.Ordinal).ToList();
        var found = new List<IndexRecord>();
        await foreach (var record in place.Index.ScanAsync(new ScanRequest(place.Scope) { Filter = Filter.And(ChunkStore.Of(document, place.Generation), Filter.In(IndexFields.Id, [.. wanted.Select(id => (FilterValue)id)])), IncludeUnavailable = true }, cancellationToken).ConfigureAwait(false))
        {
            found.Add(record);
        }

        var known = found.Select(record => record.Id).ToHashSet(StringComparer.Ordinal);
        List<ChunkBatchFailure> failures = [.. request.ChunkIds.Where(id => !known.Contains(id ?? string.Empty)).Distinct(StringComparer.Ordinal).Select(id => new ChunkBatchFailure(id ?? string.Empty, ChunkErrorCodes.NotFound, $"The document has no chunk {id}."))];
        if (found.Count == 0)
        {
            return new ChunkBatchResponse(0, failures);
        }

        var now = timeProvider.GetUtcNow();
        var filter = Filter.And(ChunkStore.Of(document, place.Generation), Filter.In(IndexFields.Id, [.. found.Select(record => (FilterValue)record.Id)]));
        if (request.Action == "delete")
        {
            await place.Index.DeleteAsync(place.Scope, filter, cancellationToken).ConfigureAwait(false);
            foreach (var record in found)
            {
                await RecordDeletionAsync(place, ChunkIdOf(record), now, cancellationToken).ConfigureAwait(false);
            }
        }
        else
        {
            var enable = request.Action == "enable";
            await place.Index.PatchAsync(place.Scope, filter, new RecordPatch(new Dictionary<string, object?> { [IndexFields.Available] = enable && place.Document.Enabled, [IndexFields.IsManual] = true }), cancellationToken).ConfigureAwait(false);
            foreach (var record in found)
            {
                await RecordAvailabilityAsync(place, ChunkIdOf(record), enable, now, cancellationToken).ConfigureAwait(false);
            }
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new ChunkBatchResponse(found.Count, failures);
    }

    /// <summary>The manual changes to a document's chunks, which the warning before a re-parse counts (FR-CHK-006).</summary>
    public async Task<Result<ManualEditSummary>> EditsAsync(DatasetId dataset, DocumentId document, CancellationToken cancellationToken)
    {
        if (await Documents.FindAsync(context, dataset, document, cancellationToken).ConfigureAwait(false) is null)
        {
            return Documents.NotFound;
        }

        var changes = await context.ChunkOverrides.AsNoTracking().Where(change => change.DocumentId == document).Select(change => new Change(change.DocumentId, change.ChunkId, change.Kind)).ToListAsync(cancellationToken).ConfigureAwait(false);
        return Summary(changes);
    }

    /// <summary>The manual changes to the chunks of a dataset's documents, which applying its settings to them drops (FR-DS-007).</summary>
    public async Task<Result<ManualEditSummary>> DatasetEditsAsync(DatasetId dataset, CancellationToken cancellationToken)
    {
        if (await Datasets.FindAsync(context, dataset, cancellationToken).ConfigureAwait(false) is null)
        {
            return Datasets.NotFound;
        }

        var changes = await context.ChunkOverrides.AsNoTracking().Where(change => change.DatasetId == dataset).Select(change => new Change(change.DocumentId, change.ChunkId, change.Kind)).ToListAsync(cancellationToken).ConfigureAwait(false);
        return Summary(changes);
    }

    private sealed record Change(DocumentId Document, string ChunkId, string Kind);

    private static ManualEditSummary Summary(List<Change> changes)
    {
        int Count(string kind) => changes.Count(change => change.Kind == kind);
        return new ManualEditSummary(
            Count(ChunkOverrideKinds.Edit),
            Count(ChunkOverrideKinds.Add),
            Count(ChunkOverrideKinds.Disable),
            Count(ChunkOverrideKinds.Delete),
            changes.Select(change => (change.Document, change.ChunkId)).Distinct().Count(),
            changes.Select(change => change.Document).Distinct().Count());
    }

    /// <summary>The parsed output of the document's active generation, before chunking (FR-CHK-007).</summary>
    public async Task<Result<ParsedDocumentView>> ParsedAsync(DatasetId dataset, DocumentId document, CancellationToken cancellationToken)
    {
        if (await Documents.FindAsync(context, dataset, document, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return Documents.NotFound;
        }

        var generation = found.ActiveGeneration == 0
            ? null
            : await context.DocumentGenerations.AsNoTracking().FirstOrDefaultAsync(row => row.DocumentId == document && row.Generation == found.ActiveGeneration, cancellationToken).ConfigureAwait(false);
        var stageResult = generation?.StageResults.FirstOrDefault(result => result.Contains("/stage/parse/", StringComparison.Ordinal));
        var parsed = stageResult is null ? null : await indexer.ReadParsedAsync(stageResult, cancellationToken).ConfigureAwait(false);
        if (parsed is null)
        {
            return Error.NotFound(ChunkErrorCodes.NotFound, "The document has no parsed output: it was not parsed yet, or its parsed output is gone.");
        }

        return new ParsedDocumentView(found.ActiveGeneration, parsed.Info.ParserId, parsed.Info.PageCount, [.. parsed.Blocks.OrderBy(block => block.Order).Select(BlockView)]);
    }

    /// <summary>A block of parsed output as the parsed view shows it.</summary>
    public static ParsedBlockView BlockView(Block block)
    {
        ArgumentNullException.ThrowIfNull(block);
        var (kind, text, level) = block switch
        {
            HeadingBlock heading => ("heading", heading.Text, (int?)heading.Level),
            ParagraphBlock paragraph => ("paragraph", paragraph.Text, null),
            ListItemBlock item => ("listItem", item.Text, item.Depth),
            TableBlock table => ("table", string.Join('\n', new[] { table.Caption }.Concat(table.Cells.GroupBy(cell => cell.Row).OrderBy(row => row.Key).Select(row => string.Join('\t', row.OrderBy(cell => cell.Column).Select(cell => cell.Text)))).Where(part => !string.IsNullOrEmpty(part))), null),
            FigureBlock figure => ("figure", string.Join('\n', new[] { figure.Caption, figure.Description, figure.OcrText }.Where(part => !string.IsNullOrEmpty(part))), null),
            FormulaBlock formula => ("formula", formula.Text ?? formula.Latex, null),
            CodeBlock code => ("code", code.Text, null),
            HeaderFooterBlock margin => ("headerFooter", margin.Text, null),
            MediaSegmentBlock segment => ("mediaSegment", segment.Text, null),
            RecordBlock row => ("record", string.Join('\n', row.Fields.Select(field => $"{field.Key}: {field.Value}")), null),
            _ => ("block", string.Empty, null),
        };
        return new ParsedBlockView(block.Order, kind, text, block.Position?.PageIndex, block.Position is { Box: var box } ? [box.Left, box.Top, box.Right, box.Bottom] : null, level);
    }

    /// <summary>A rough count of a text's tokens, four characters each, for a text written by hand; the indexer counts alike.</summary>
    public static int TokenEstimate(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return text.Length == 0 ? 0 : Math.Max(1, (text.Length + 3) / 4);
    }

    // The change a request gives, checked: a text that is not empty, and lists of trimmed items that are not empty.
    private static Result<ChunkPatch> CheckPatch(string? text, IReadOnlyList<string>? keywords, IReadOnlyList<string>? questions, IReadOnlyList<string>? tags)
    {
        var problems = new List<KeyValuePair<string, string>>();
        if (text is not null && (text.Trim().Length == 0 || text.Length > MaximumTextLength))
        {
            problems.Add(new("text", $"A chunk's text has 1 to {MaximumTextLength} characters."));
        }

        IReadOnlyList<string>? Items(string name, IReadOnlyList<string>? items)
        {
            if (items is null)
            {
                return null;
            }

            List<string> kept = [.. items.Select(item => item?.Trim() ?? string.Empty).Where(item => item.Length > 0).Distinct(StringComparer.Ordinal)];
            if (kept.Count > MaximumItems || kept.Any(item => item.Length > MaximumItemLength))
            {
                problems.Add(new(name, $"A chunk has at most {MaximumItems} {name}, each of at most {MaximumItemLength} characters."));
            }

            return kept;
        }

        var patch = new ChunkPatch(text?.Trim(), Items("keywords", keywords), Items("questions", questions), Items("tags", tags));
        return problems.Count > 0 ? new ValidationError(problems, ChunkErrorCodes.Invalid) : patch;
    }

    // The record with the change, marked as changed by hand.
    private static IndexRecord Apply(IndexRecord record, ChunkPatch patch, bool available, DateTimeOffset now)
    {
        var fields = new Dictionary<string, object?>(record.Fields, StringComparer.Ordinal) { [IndexFields.IsManual] = true, [IndexFields.UpdatedAt] = now, [IndexFields.Available] = available };
        if (patch.Text is { } text)
        {
            fields[IndexFields.Text] = text;
            fields[IndexFields.TokenCount] = TokenEstimate(text);
        }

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

        return record with { Fields = fields, Vector = default };
    }

    // The chunk's own id, which its overrides name; a record written before the field was has its record id.
    private static string ChunkIdOf(IndexRecord record) => IndexValues.Text(record.Fields.GetValueOrDefault(IndexFields.ChunkId)) is { Length: > 0 } own ? own : record.Id;

    private static string TitleOf(string name)
    {
        var title = Path.GetFileNameWithoutExtension(name);
        return string.IsNullOrWhiteSpace(title) ? name : title;
    }

    private static async Task<int> NextOrdinalAsync(Place place, CancellationToken cancellationToken)
    {
        await foreach (var last in place.Index.ScanAsync(new ScanRequest(place.Scope) { Filter = ChunkStore.Of(place.Document.Id, place.Generation), OrderBy = [new SortField(IndexFields.Ordinal, Descending: true)], IncludeUnavailable = true, Limit = 1 }, cancellationToken).ConfigureAwait(false))
        {
            return (int)IndexValues.Number(last.Fields.GetValueOrDefault(IndexFields.Ordinal)) + 1;
        }

        return 0;
    }

    private async Task<List<ChunkOverride>> ChangesAsync(Place place, string chunkId, CancellationToken cancellationToken) =>
        await context.ChunkOverrides.Where(change => change.DocumentId == place.Document.Id && change.ChunkId == chunkId).ToListAsync(cancellationToken).ConfigureAwait(false);

    // An edit merges into the chunk's addition when it was added by hand, and into its edit otherwise.
    private async Task RecordEditAsync(Place place, string chunkId, ChunkPatch patch, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var changes = await ChangesAsync(place, chunkId, cancellationToken).ConfigureAwait(false);
        if (changes.FirstOrDefault(change => change.Kind == ChunkOverrideKinds.Add) is { } added)
        {
            added.Merge(patch, now);
        }
        else if (changes.FirstOrDefault(change => change.Kind == ChunkOverrideKinds.Edit) is { } edited)
        {
            edited.Merge(patch, now);
        }
        else
        {
            context.ChunkOverrides.Add(ChunkOverride.Create(new IdFactory(timeProvider).NewGuid(), place.Document.WorkspaceId, place.Document.DatasetId, place.Document.Id, place.Generation, chunkId, ChunkOverrideKinds.Edit, patch, now));
        }
    }

    private async Task RecordAvailabilityAsync(Place place, string chunkId, bool available, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var disabled = (await ChangesAsync(place, chunkId, cancellationToken).ConfigureAwait(false)).FirstOrDefault(change => change.Kind == ChunkOverrideKinds.Disable);
        if (available && disabled is not null)
        {
            context.ChunkOverrides.Remove(disabled);
        }
        else if (!available && disabled is null)
        {
            context.ChunkOverrides.Add(ChunkOverride.Create(new IdFactory(timeProvider).NewGuid(), place.Document.WorkspaceId, place.Document.DatasetId, place.Document.Id, place.Generation, chunkId, ChunkOverrideKinds.Disable, new ChunkPatch(), now));
        }
    }

    // A chunk added by hand leaves no trace; any other is recorded as deleted, its other changes dropped.
    private async Task RecordDeletionAsync(Place place, string chunkId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var changes = await ChangesAsync(place, chunkId, cancellationToken).ConfigureAwait(false);
        var added = changes.Any(change => change.Kind == ChunkOverrideKinds.Add);
        context.ChunkOverrides.RemoveRange(changes.Where(change => added || change.Kind != ChunkOverrideKinds.Delete));
        if (!added && !changes.Any(change => change.Kind == ChunkOverrideKinds.Delete))
        {
            context.ChunkOverrides.Add(ChunkOverride.Create(new IdFactory(timeProvider).NewGuid(), place.Document.WorkspaceId, place.Document.DatasetId, place.Document.Id, place.Generation, chunkId, ChunkOverrideKinds.Delete, new ChunkPatch(), now));
        }
    }

    // The document, its dataset, and the index of its active generation; a document of no generation has no chunks to change.
    private async Task<Result<Place>> LocateAsync(DatasetId datasetId, DocumentId documentId, CancellationToken cancellationToken)
    {
        var document = await Documents.FindAsync(context, datasetId, documentId, cancellationToken).ConfigureAwait(false);
        var dataset = document is null ? null : await Datasets.FindAsync(context, datasetId, cancellationToken).ConfigureAwait(false);
        if (document is null || dataset is null)
        {
            return Documents.NotFound;
        }

        if (document.ActiveGeneration == 0)
        {
            return _noGeneration;
        }

        try
        {
            var collection = CollectionName.Chunks(dataset.EmbeddingDimensions);
            await search.GetStatsAsync(collection, cancellationToken).ConfigureAwait(false);
            return new Place(document, dataset, new IndexScope(document.WorkspaceId, datasetId), search.GetIndex(collection), document.ActiveGeneration);
        }
        catch (PermanentPortException)
        {
            return _noGeneration;
        }
    }

    private sealed record Place(Document Document, Dataset Dataset, IndexScope Scope, ISearchIndex Index, int Generation);
}
