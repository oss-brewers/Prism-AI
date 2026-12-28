using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Analysis;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Pipeline;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Reading;

/// <summary>The limits of the direct reads of chunks (design document 06, section 14.1), under <c>Prism:Rag:Retrieval:Reading</c>.</summary>
internal sealed class ChunkReadingOptions
{
    /// <summary>The most records a regular-expression search reads when the store cannot match a pattern itself.</summary>
    public int ScanBudget { get; set; } = 5000;

    /// <summary>The longest one match of a pattern may take, in milliseconds.</summary>
    public int RegexTimeoutMs { get; set; } = 100;

    /// <summary>How many characters a snippet keeps on each side of what matched.</summary>
    public int SnippetRadius { get; set; } = 120;

    /// <summary>The first setting out of its range, or null.</summary>
    public string? Problem() =>
        ScanBudget < 1 ? "Reading:ScanBudget must be at least 1."
        : RegexTimeoutMs < 1 ? "Reading:RegexTimeoutMs must be at least 1."
        : SnippetRadius < 10 ? "Reading:SnippetRadius must be at least 10."
        : null;
}

/// <summary>
/// <see cref="IChunkReader"/> over the search store: each read resolves the datasets as the current user may read them,
/// checks that the documents named are theirs, confines the store's request to the workspace, the datasets and those
/// documents, and drops the records of a generation being replaced.
/// </summary>
internal sealed class ChunkReader(
    ISearchIndexProvider search,
    IDatasetCatalog catalog,
    ITransitionSetProvider transitions,
    IKnowledgeContext workspace,
    IQueryAnalyzer analyzer,
    QueryEmbeddingCache embeddings,
    IModelResolver models,
    ChunkReadingOptions options,
    DocumentAccessFilter access) : IChunkReader
{
    /// <summary>The feature that the reader's embedding calls are counted against.</summary>
    public const string Feature = ModelFeatures.RetrievalEmbed;

    public ChunkSearchModes Modes =>
        (search.Capabilities.HasFlag(SearchCapabilities.Lexical) ? ChunkSearchModes.Keyword : ChunkSearchModes.None)
        | (search.Capabilities.HasFlag(SearchCapabilities.Dense) ? ChunkSearchModes.Semantic : ChunkSearchModes.None);

    public async Task<Result<IReadOnlyList<ChunkHit>>> GrepAsync(ChunkScope scope, string pattern, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        Regex expression;
        try
        {
            expression = new Regex(pattern ?? string.Empty, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(options.RegexTimeoutMs));
        }
        catch (ArgumentException exception)
        {
            return Error.Validation(RetrievalErrors.InvalidPattern, $"The pattern is not a regular expression: {exception.Message}");
        }

        if (string.IsNullOrEmpty(pattern))
        {
            return Error.Validation(RetrievalErrors.InvalidPattern, "Give a pattern to search for.");
        }

        var resolved = await ResolveAsync(scope, cancellationToken).ConfigureAwait(false);
        if (resolved.IsFailure)
        {
            return resolved.Error;
        }

        var read = resolved.Value;
        var index = search.GetIndex(read.Collection);
        var matched = new List<IndexRecord>();
        if (search.Capabilities.HasFlag(SearchCapabilities.Regex))
        {
            var found = await index.SearchAsync(
                new SearchRequest(read.Scope) { Regex = new RegexQuery(pattern), Filter = read.Filter, Limit = SearchRequest.MaximumLimit },
                cancellationToken).ConfigureAwait(false);
            matched.AddRange(found.Hits.Select(hit => hit.Record).Where(read.IsVisible));
        }
        else
        {
            // The store cannot match a pattern: walk the scope in reading order within the budget.
            await foreach (var record in index.ScanAsync(new ScanRequest(read.Scope) { Filter = read.Filter, OrderBy = _readingOrder, Limit = options.ScanBudget }, cancellationToken).ConfigureAwait(false))
            {
                if (read.IsVisible(record) && Matches(expression, Text(record)))
                {
                    matched.Add(record);
                    if (matched.Count >= IChunkReader.GrepLimit)
                    {
                        break;
                    }
                }
            }
        }

        var ordered = matched.OrderBy(record => record.Document?.Value ?? Guid.Empty).ThenBy(Ordinal).ThenBy(record => record.Id, StringComparer.Ordinal).Take(IChunkReader.GrepLimit).ToList();
        return await HitsAsync(ordered, record => 0, record => Snippet(Text(record), Around(expression, Text(record))), cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<IReadOnlyList<ChunkHit>>> SearchKeywordsAsync(ChunkScope scope, string query, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var resolved = await ResolveAsync(scope, cancellationToken).ConfigureAwait(false);
        if (resolved.IsFailure)
        {
            return resolved.Error;
        }

        var read = resolved.Value;
        if (!search.Capabilities.HasFlag(SearchCapabilities.Lexical) || string.IsNullOrWhiteSpace(query))
        {
            return Array.Empty<ChunkHit>();
        }

        var analysis = await analyzer.AnalyzeAsync(new QueryAnalysisRequest(query, read.Language, read.Scope.Workspace, read.Scope.Datasets), cancellationToken).ConfigureAwait(false);
        if (analysis.Lexical is not { } lexical || lexical.Terms.Count == 0)
        {
            return Array.Empty<ChunkHit>();
        }

        var take = Math.Clamp(limit, 1, 100);
        var found = await search.GetIndex(read.Collection).SearchAsync(
            new SearchRequest(read.Scope) { Lexical = lexical with { K = take * 2 }, Filter = read.Filter, Limit = take * 2 },
            cancellationToken).ConfigureAwait(false);
        var terms = analysis.Terms.Select(term => term.Text).Where(term => term.Length > 0).ToList();
        var hits = found.Hits.Where(hit => read.IsVisible(hit.Record)).Take(take).ToList();
        var scores = hits.ToDictionary(hit => hit.Record.Id, hit => hit.LexicalScore ?? hit.Score, StringComparer.Ordinal);
        return await HitsAsync([.. hits.Select(hit => hit.Record)], record => scores[record.Id], record => Snippet(Text(record), FirstTerm(Text(record), terms)), cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<IReadOnlyList<ChunkHit>>> SearchSemanticAsync(ChunkScope scope, string query, int limit, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        var resolved = await ResolveAsync(scope, cancellationToken).ConfigureAwait(false);
        if (resolved.IsFailure)
        {
            return resolved.Error;
        }

        var read = resolved.Value;
        if (!search.Capabilities.HasFlag(SearchCapabilities.Dense) || string.IsNullOrWhiteSpace(query) || read.EmbeddingModel is not { } model || !ModelTarget.IsValid(model))
        {
            return Array.Empty<ChunkHit>();
        }

        var text = query.Trim();
        var vector = await embeddings.GetAsync(read.EmbeddingModel, text, async token =>
        {
            var generator = await models.EmbeddingAsync(new ModelUse(Feature), model, token).ConfigureAwait(false);
            return await generator.GenerateVectorAsync(text, cancellationToken: token).ConfigureAwait(false);
        }, cancellationToken).ConfigureAwait(false);
        var take = Math.Clamp(limit, 1, 100);
        var found = await search.GetIndex(read.Collection).SearchAsync(
            new SearchRequest(read.Scope) { Dense = new DenseQuery(vector, take * 2), Filter = read.Filter, Limit = take * 2 },
            cancellationToken).ConfigureAwait(false);
        var hits = found.Hits.Where(hit => read.IsVisible(hit.Record)).Take(take).ToList();
        var scores = hits.ToDictionary(hit => hit.Record.Id, hit => hit.DenseScore ?? hit.Score, StringComparer.Ordinal);
        return await HitsAsync([.. hits.Select(hit => hit.Record)], record => scores[record.Id], record => Snippet(Text(record), 0), cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result<ChunkListing>> ListAsync(ChunkScope scope, DocumentId document, IReadOnlyList<string> chunks, int neighbours, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(chunks);
        var resolved = await ResolveAsync(scope with { Documents = [document] }, cancellationToken).ConfigureAwait(false);
        if (resolved.IsFailure)
        {
            return resolved.Error;
        }

        var read = resolved.Value;
        var index = search.GetIndex(read.Collection);
        var all = new List<IndexRecord>();
        await foreach (var record in index.ScanAsync(new ScanRequest(read.Scope) { Filter = read.Filter, OrderBy = _readingOrder }, cancellationToken).ConfigureAwait(false))
        {
            if (read.IsVisible(record))
            {
                all.Add(record);
            }
        }

        all = [.. all.OrderBy(Ordinal).ThenBy(record => record.Id, StringComparer.Ordinal)];
        var around = Math.Clamp(neighbours, 0, 10);
        var keep = new SortedSet<int>();
        foreach (var chunk in chunks.Distinct(StringComparer.Ordinal))
        {
            var at = all.FindIndex(record => string.Equals(record.Id, chunk, StringComparison.Ordinal) || string.Equals(Field(record, IndexFields.ChunkId), chunk, StringComparison.Ordinal));
            if (at < 0)
            {
                continue;
            }

            for (var position = Math.Max(0, at - around); position <= Math.Min(all.Count - 1, at + around); position++)
            {
                keep.Add(position);
            }
        }

        var listed = await HitsAsync([.. keep.Select(position => all[position])], _ => 0, record => Text(record), cancellationToken).ConfigureAwait(false);
        var names = await catalog.DocumentNamesAsync([document], cancellationToken).ConfigureAwait(false);
        return new ChunkListing(document, names.GetValueOrDefault(document, string.Empty), all.Count, listed.Value);
    }

    public async Task<Result<IReadOnlyList<DocumentMatch>>> SearchMetadataAsync(ChunkScope scope, IReadOnlyList<MetadataCondition> conditions, string logic, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(conditions);
        if (conditions.Count == 0)
        {
            return Error.Validation(RetrievalErrors.Invalid, "conditions: give at least one condition.");
        }

        var resolved = await ResolveAsync(scope, cancellationToken).ConfigureAwait(false);
        if (resolved.IsFailure)
        {
            return resolved.Error;
        }

        var read = resolved.Value;
        var (filter, problems) = MetadataConditionTranslator.Translate(conditions, string.Equals(logic, "or", StringComparison.OrdinalIgnoreCase) ? "or" : "and", MetadataFilterStep.Fields(read.Datasets));
        if (filter is null)
        {
            return Error.Validation(RetrievalErrors.Invalid, $"conditions: {string.Join(" ", problems)}");
        }

        var combined = read.Filter is null ? filter : Filter.And(read.Filter, filter);
        var buckets = await search.GetIndex(read.Collection).FacetAsync(new FacetRequest(read.Scope, IndexFields.DocumentId) { Filter = combined, MaximumBuckets = 200 }, cancellationToken).ConfigureAwait(false);
        var documents = buckets.Select(bucket => DocumentId.TryParse(Key(bucket.Value), out var id) ? (id, (int)bucket.Count) : default)
            .Where(entry => !entry.id.IsEmpty)
            .ToList();
        var names = await catalog.DocumentNamesAsync([.. documents.Select(entry => entry.id)], cancellationToken).ConfigureAwait(false);
        return documents.Select(entry => new DocumentMatch(entry.id, names.GetValueOrDefault(entry.id, string.Empty), entry.Item2)).OrderBy(match => match.Name, StringComparer.Ordinal).ToList();
    }

    private static readonly IReadOnlyList<SortField> _readingOrder = [new(IndexFields.DocumentId), new(IndexFields.Ordinal)];

    // What every read needs: the datasets as the user may read them, the store's scope and filter, and the transition set.
    private async Task<Result<Read>> ResolveAsync(ChunkScope scope, CancellationToken cancellationToken)
    {
        var current = workspace.Current ?? throw new InvalidOperationException("A read of chunks runs in a workspace.");
        var ids = scope.Datasets.Distinct().ToList();
        if (ids.Count == 0 || ids.Any(id => id.IsEmpty))
        {
            return Error.Validation(RetrievalErrors.Invalid, "datasets: give at least one dataset.");
        }

        var found = await catalog.ReadableAsync(ids, cancellationToken).ConfigureAwait(false);
        if (found.Count != ids.Count || found.Any(dataset => dataset.Workspace != current))
        {
            return Error.NotFound(RetrievalErrors.DatasetNotFound, "A dataset does not exist, or you cannot see it.");
        }

        if (found.Select(dataset => dataset.EmbeddingModel).Distinct(StringComparer.Ordinal).Count() > 1 || found.Select(dataset => dataset.EmbeddingDimensions).Distinct().Count() > 1)
        {
            return Error.Validation(RetrievalErrors.EmbeddingModelsDiffer, "The datasets use different embedding models; read datasets of one embedding model together.");
        }

        var indexScope = new IndexScope(current, ids);
        var collection = CollectionName.Chunks(found[0].EmbeddingDimensions);

        // The records the caller's document access lists keep from them are left out of every read (FR-CON-011); a named
        // document the caller may not read is not found.
        var filter = await access.ForAsync(found, cancellationToken).ConfigureAwait(false);
        if (scope.Documents is { Count: > 0 } documents)
        {
            var named = documents.Distinct().ToList();
            var those = Filter.In(IndexFields.DocumentId, [.. named.Select(document => (FilterValue)document.ToString())]);
            filter = filter is null ? those : Filter.And(filter, those);
            var present = await search.GetIndex(collection).FacetAsync(new FacetRequest(indexScope, IndexFields.DocumentId) { Filter = filter, MaximumBuckets = named.Count + 1 }, cancellationToken).ConfigureAwait(false);
            var seen = present.Select(bucket => Key(bucket.Value)).ToHashSet(StringComparer.Ordinal);
            if (named.Any(document => !seen.Contains(document.ToString())))
            {
                return Error.NotFound(RetrievalErrors.DocumentNotFound, "A document is not one of the datasets searched, or you cannot see it.");
            }
        }

        var transition = await transitions.GetAsync(ids, cancellationToken).ConfigureAwait(false);
        return new Read(found, indexScope, collection, filter, transition, found[0].EmbeddingModel, found[0].Language);
    }

    private async Task<Result<IReadOnlyList<ChunkHit>>> HitsAsync(IReadOnlyList<IndexRecord> records, Func<IndexRecord, double> score, Func<IndexRecord, string> snippet, CancellationToken cancellationToken)
    {
        var documents = records.Select(record => record.Document).OfType<DocumentId>().Distinct().ToList();
        var names = documents.Count == 0 ? new Dictionary<DocumentId, string>() : await catalog.DocumentNamesAsync(documents, cancellationToken).ConfigureAwait(false);
        return records.Select(record => new ChunkHit(Chunk(record, names, score(record)), Ordinal(record), snippet(record))).ToList();
    }

    private static RankedChunk Chunk(IndexRecord record, IReadOnlyDictionary<DocumentId, string> names, double score)
    {
        var fields = record.Fields;
        var document = record.Document ?? default;
        return new RankedChunk(
            record.Id,
            RecordFields.Text(fields.GetValueOrDefault(IndexFields.Kind)) ?? "text",
            Text(record),
            null,
            document,
            names.GetValueOrDefault(document, string.Empty),
            record.Dataset,
            [.. RecordFields.List(fields.GetValueOrDefault(IndexFields.Pages)).Select(page => (int)Ranking.RankFeatureScorer.Number(page))],
            RecordFields.Json(fields.GetValueOrDefault(IndexFields.Positions)),
            RecordFields.Text(fields.GetValueOrDefault(IndexFields.ImageRef)),
            [.. RecordFields.List(fields.GetValueOrDefault(IndexFields.HeadingPath)).Select(RecordFields.Text).OfType<string>()],
            RecordFields.Json(fields.GetValueOrDefault(IndexFields.Metadata)),
            Uri.TryCreate(RecordFields.Text(fields.GetValueOrDefault(IndexFields.SourceUrl)), UriKind.Absolute, out var source) ? source : null,
            score,
            0,
            0,
            0);
    }

    private static string Key(FilterValue value) => value.Value as string ?? value.ToString();

    private static string Text(IndexRecord record) => RecordFields.Text(record.Fields.GetValueOrDefault(IndexFields.Text)) ?? string.Empty;

    private static string? Field(IndexRecord record, string field) => RecordFields.Text(record.Fields.GetValueOrDefault(field));

    private static int Ordinal(IndexRecord record) => (int)Ranking.RankFeatureScorer.Number(record.Fields.GetValueOrDefault(IndexFields.Ordinal));

    private static bool Matches(Regex expression, string text)
    {
        try
        {
            return expression.IsMatch(text);
        }
        catch (RegexMatchTimeoutException)
        {
            return false;
        }
    }

    private static int Around(Regex expression, string text)
    {
        try
        {
            var match = expression.Match(text);
            return match.Success ? match.Index : 0;
        }
        catch (RegexMatchTimeoutException)
        {
            return 0;
        }
    }

    private static int FirstTerm(string text, IReadOnlyList<string> terms)
    {
        var first = terms.Select(term => text.IndexOf(term, StringComparison.OrdinalIgnoreCase)).Where(at => at >= 0).DefaultIfEmpty(0).Min();
        return first;
    }

    // The text around a position, cut at word boundaries where it can be, with an ellipsis where it was cut.
    private string Snippet(string text, int at)
    {
        var radius = options.SnippetRadius;
        if (text.Length <= radius * 2)
        {
            return text.Trim();
        }

        var start = Math.Max(0, at - radius);
        var end = Math.Min(text.Length, at + radius);
        if (start > 0 && text.IndexOf(' ', start, StringComparison.Ordinal) is var space and >= 0 && space < at)
        {
            start = space + 1;
        }

        if (end < text.Length && text.LastIndexOf(' ', end - 1, StringComparison.Ordinal) is var last and > 0 && last > at)
        {
            end = last;
        }

        return $"{(start > 0 ? "…" : string.Empty)}{text[start..end].Trim()}{(end < text.Length ? "…" : string.Empty)}";
    }

    private sealed record Read(IReadOnlyList<SearchableDataset> Datasets, IndexScope Scope, CollectionName Collection, Filter? Filter, TransitionSet Transition, string EmbeddingModel, string Language)
    {
        public bool IsVisible(IndexRecord record) => Transition.IsVisible(record.Document, record.Generation);
    }
}
