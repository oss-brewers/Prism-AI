using System.Text;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Retrieval.Ranking;

namespace PrismRag.Retrieval.Pipeline;

/// <summary>
/// Step 1000, with <c>expandStructure</c> (design document 06, section 10; FR-RET-015): a result of a document with a
/// compiled outline is widened to its enclosing section, the section's chunks read by id and joined in reading order
/// around the result, within <c>structureBudget</c> tokens; the result's own text is the matched span. A result whose
/// section cannot be read, or that has none, stays as it is.
/// </summary>
internal sealed class StructureExpansionStep(ISearchIndexProvider search, IEnumerable<INavigationService> navigation) : IBuiltInRetrievalStep
{
    public string Id => RetrievalSteps.StructureExpansion;

    public int Order => 1000;

    public async Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var run = RetrievalRun.Of(context);
        if (run.Settings.ExpandStructure && navigation.FirstOrDefault() is { } service && run.Page is { Count: > 0 } page)
        {
            var index = search.GetIndex(run.Collection);
            var widened = new List<RankedRecord>(page.Count);
            var count = 0;
            foreach (var ranked in page)
            {
                var record = ranked.Record;
                var section = record.Document is { } document
                    ? await service.SectionOfAsync(record.Dataset, document, record.Id, cancellationToken).ConfigureAwait(false)
                    : [];
                if (section.Count <= 1)
                {
                    widened.Add(ranked);
                    continue;
                }

                var records = (await Task.WhenAll(section.Select(id => index.GetAsync(context.Scope!, id, FieldSelection.All, cancellationToken))).ConfigureAwait(false)).OfType<IndexRecord>().ToList();
                var text = Widen(records, record.Id, run.Settings.StructureBudget);
                if (text is null)
                {
                    widened.Add(ranked);
                    continue;
                }

                var own = RecordFields.Text(record.Fields.GetValueOrDefault(IndexFields.Text)) ?? string.Empty;
                var fields = new Dictionary<string, object?>(record.Fields, StringComparer.Ordinal) { [IndexFields.Text] = text };
                widened.Add(ranked with { Record = record with { Fields = fields }, MatchedSpans = [.. ranked.MatchedSpans, own], Via = "structure" });
                count++;
            }

            run.Page = widened;
            run.Note($"{count} result{(count == 1 ? string.Empty : "s")} widened to {(count == 1 ? "its" : "their")} section.");
        }

        await next(context, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Roughly how many tokens a text is: four characters each.</summary>
    public static int Tokens(string text) => ((text?.Length ?? 0) + 3) / 4;

    /// <summary>
    /// The section's text around one of its chunks: that chunk, then its neighbours in reading order, nearer first, while
    /// the budget allows; null when the chunk is not among them. The text never holds more tokens than the budget allows,
    /// unless the chunk alone does.
    /// </summary>
    public static string? Widen(IReadOnlyList<IndexRecord> section, string chunkId, int budget)
    {
        ArgumentNullException.ThrowIfNull(section);
        var ordered = section.OrderBy(record => RankFeatureScorer.Number(record.Fields.GetValueOrDefault(IndexFields.Ordinal))).ToList();
        var at = ordered.FindIndex(record => record.Id == chunkId);
        if (at < 0)
        {
            return null;
        }

        string TextOf(int position) => RecordFields.Text(ordered[position].Fields.GetValueOrDefault(IndexFields.Text)) ?? string.Empty;
        var (first, last) = (at, at);
        var used = Tokens(TextOf(at));
        for (var step = 1; first > 0 || last < ordered.Count - 1; step++)
        {
            var grew = false;
            foreach (var position in new[] { at - step, at + step })
            {
                if (position < 0 || position >= ordered.Count || (position < first - 1) || (position > last + 1))
                {
                    continue;
                }

                var cost = Tokens(TextOf(position));
                if (used + cost > budget)
                {
                    continue;
                }

                used += cost;
                (first, last) = (Math.Min(first, position), Math.Max(last, position));
                grew = true;
            }

            if (!grew)
            {
                break;
            }
        }

        var text = new StringBuilder();
        for (var position = first; position <= last; position++)
        {
            text.Append(text.Length == 0 ? string.Empty : "\n\n").Append(TextOf(position));
        }

        return text.ToString();
    }
}

/// <summary>
/// Step 1000, with <c>expandGraph</c> (design document 05, section 13.3): the entities of the datasets' compiled graphs that
/// the question names bring in the source chunks of their neighbours, those not on the page already, as further results
/// after it, at most a quarter of top-N, marked <c>via: graph</c>.
/// </summary>
internal sealed class GraphExpansionStep(ISearchIndexProvider search, IEnumerable<INavigationService> navigation) : IBuiltInRetrievalStep
{
    public string Id => RetrievalSteps.GraphExpansion;

    public int Order => 1000;

    /// <summary>The most chunks the graph adds for a top-N.</summary>
    public static int Cap(int topN) => Math.Max(1, (int)Math.Ceiling(topN * 0.25));

    public async Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(next);
        var run = RetrievalRun.Of(context);
        if (run.Settings.ExpandGraph && navigation.FirstOrDefault() is { } service && run.Page is { } page)
        {
            var neighbourhoods = await service.NeighboursAsync([.. run.Datasets.Select(dataset => dataset.Id)], run.Request.Question, cancellationToken).ConfigureAwait(false);
            var onPage = page.Select(ranked => ranked.Record.Id).ToHashSet(StringComparer.Ordinal);
            var wanted = neighbourhoods.SelectMany(neighbourhood => neighbourhood.NeighbourChunkIds).Where(id => !onPage.Contains(id)).Distinct(StringComparer.Ordinal).Take(Cap(run.Settings.TopN)).ToList();
            if (wanted.Count > 0)
            {
                var index = search.GetIndex(run.Collection);
                // A neighbour read by its id may be of a document the caller's access lists keep from them (FR-CON-011).
                var records = (await Task.WhenAll(wanted.Select(id => index.GetAsync(context.Scope!, id, FieldSelection.All, cancellationToken))).ConfigureAwait(false)).OfType<IndexRecord>()
                    .Where(record => run.AccessFilter is not { } access || FilterEvaluator.Matches(access, record)).ToList();
                var floor = page.Count == 0 ? 0 : page.Min(ranked => ranked.Relevance);
                run.Page = [.. page, .. records.Select(record => new RankedRecord(record, floor, 0, 0, 0) { Via = "graph" })];
                run.Note($"{records.Count} chunk{(records.Count == 1 ? string.Empty : "s")} added from the graph's neighbours of {string.Join(", ", neighbourhoods.Select(neighbourhood => neighbourhood.Entity))}.");
            }
        }

        await next(context, cancellationToken).ConfigureAwait(false);
    }
}
