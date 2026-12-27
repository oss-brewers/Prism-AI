using System.Collections;
using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Caching.Distributed;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Analysis;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Ranking;
using PrismRag.SharedKernel;

namespace PrismRag.Retrieval.Pipeline;

/// <summary>The numbers of the pipeline (design document 06, sections 6 and 7), each with the default the design gives.</summary>
internal sealed class PipelineOptions
{
    /// <summary>How many matches the lexical leg contributes.</summary>
    public int LexicalTopK { get; set; } = 1024;

    /// <summary>How many neighbours the dense leg contributes.</summary>
    public int DenseTopK { get; set; } = 1024;

    /// <summary>The similarity below which the dense leg drops a neighbour.</summary>
    public double MinimumSimilarity { get; set; } = 0.1;

    /// <summary>The share of the terms a record must match on the relaxed pass (FR-RET-008).</summary>
    public double RelaxedMinimumShouldMatch { get; set; } = 0.1;

    /// <summary>The dense leg's floor on the relaxed pass, raised while the term match is lowered.</summary>
    public double RelaxedMinimumSimilarity { get; set; } = 0.17;

    /// <summary>How long the vector of a query is kept.</summary>
    public TimeSpan QueryEmbeddingLifetime { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>The most query vectors kept.</summary>
    public int QueryEmbeddingCapacity { get; set; } = 10_000;

    /// <summary>The first problem of the settings, or null when they are valid.</summary>
    public string? Problem() =>
        LexicalTopK is < 1 or > SearchRequest.MaximumLimit || DenseTopK is < 1 or > SearchRequest.MaximumLimit ? $"The legs contribute from 1 to {SearchRequest.MaximumLimit} candidates."
        : new[] { MinimumSimilarity, RelaxedMinimumShouldMatch, RelaxedMinimumSimilarity }.Any(value => value is < 0 or > 1) ? "The similarity floors and the relaxed term match are from 0 to 1."
        : QueryEmbeddingLifetime <= TimeSpan.Zero || QueryEmbeddingCapacity < 1 ? "The query vectors are kept for a while and at least one of them."
        : null;
}

/// <summary>
/// The module's own state of one retrieval, beside the stable <see cref="RetrievalContext"/> a plugin step sees, under
/// <see cref="Key"/> in its items.
/// </summary>
internal sealed class RetrievalRun(RetrievalRequest request)
{
    /// <summary>The key of the run in the context's items.</summary>
    public const string Key = "retrieval.run";

    private readonly List<string> _notes = [];

    public RetrievalRequest Request { get; } = request;

    public RetrievalSettings Settings => Request.Settings;

    /// <summary>Why the retrieval stopped, when a step refused it.</summary>
    public Error? Error { get; set; }

    public IReadOnlyList<SearchableDataset> Datasets { get; set; } = [];

    public CollectionName Collection { get; set; }

    public string EmbeddingModel { get; set; } = string.Empty;

    public string? Language { get; set; }

    public TransitionSet Transition { get; set; } = TransitionSet.Empty;

    public AnalyzedQuery? Analysis { get; set; }

    /// <summary>The key terms keyword analysis found, which the keyword leg adds (step 300).</summary>
    public IReadOnlyList<string> KeyTerms { get; set; } = [];

    /// <summary>The translations of the query, which the keyword leg searches beside it (step 300).</summary>
    public IReadOnlyList<QueryVariant> Variants { get; set; } = [];

    /// <summary>
    /// The access filter of document access lists for the caller (step 150), or null when they see every document read: a
    /// step that reads records by id, such as the graph expansion, keeps only those it lets through.
    /// </summary>
    public PrismRag.Abstractions.Search.Filter? AccessFilter { get; set; }

    /// <summary>A strategy's filter, joined to the scope's by <c>and</c> (L08, section 2): it can only narrow.</summary>
    public PrismRag.Abstractions.Search.Filter? ExtraFilter { get; init; }

    /// <summary>The metadata filter, when the store cannot apply it in its query, which recall applies to the candidates (step 400).</summary>
    public PrismRag.Abstractions.Search.Filter? PostFilter { get; set; }

    public ITextAnalyzer? Analyzer { get; set; }

    /// <summary>How many candidates recall asks for: the ranking window plus the documents in transition.</summary>
    public int CandidateLimit { get; set; }

    /// <summary>Fetches a further page of recall's candidates, for the refill of the generation guard.</summary>
    public Func<int, int, CancellationToken, Task<IReadOnlyList<SearchHit>>>? Fetch { get; set; }

    public IReadOnlyList<RankedRecord>? Ranked { get; set; }

    /// <summary>The ranked results that passed the threshold, over every page.</summary>
    public IReadOnlyList<RankedRecord>? Kept { get; set; }

    public IReadOnlyList<RankedRecord>? Page { get; set; }

    public RetrievalResponse? Response { get; set; }

    public static RetrievalRun Of(RetrievalContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Items.TryGetValue(Key, out var run) && run is RetrievalRun found
            ? found
            : throw new InvalidOperationException("A built-in retrieval step runs only in a retrieval the retrieval service started.");
    }

    /// <summary>Notes what the current step did, for the trace.</summary>
    public void Note(string note) => _notes.Add(note);

    public IReadOnlyList<string> TakeNotes()
    {
        var notes = _notes.ToList();
        _notes.Clear();
        return notes;
    }

    /// <summary>How many candidates there are at this point: the page, else the ranked results, else recall's hits.</summary>
    public int Count(RetrievalContext context) => Page?.Count ?? Kept?.Count ?? Ranked?.Count ?? context.Candidates.Count;
}

/// <summary>A step of the pipeline the module provides, which takes a built-in slot.</summary>
internal interface IBuiltInRetrievalStep : IRetrievalStep;

/// <summary>
/// The retrieval pipeline (design document 06, section 1): the built-in steps and the plugins' steps in the order of
/// their slots, a plugin's after a built-in step of the same slot, as one chain of delegates. Each step is timed up to
/// the moment it hands on, and the trace records it then, with how many candidates there are and what it noted.
/// </summary>
internal sealed class RetrievalPipeline
{
    private readonly RetrievalMetrics _metrics;
    private readonly TimeProvider _clock;

    public RetrievalPipeline(IEnumerable<IBuiltInRetrievalStep> builtIn, IEnumerable<IRetrievalStep> plugins, RetrievalMetrics metrics, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(builtIn);
        ArgumentNullException.ThrowIfNull(plugins);
        _metrics = metrics;
        _clock = clock;
        Steps = [.. builtIn.Select((step, index) => (Step: (IRetrievalStep)step, Group: 0, Index: index))
            .Concat(plugins.Select((step, index) => (Step: step, Group: 1, Index: index)))
            .OrderBy(entry => entry.Step.Order)
            .ThenBy(entry => entry.Group)
            .ThenBy(entry => entry.Index)
            .Select(entry => entry.Step)];
    }

    public IReadOnlyList<IRetrievalStep> Steps { get; }

    public async Task<IReadOnlyList<RetrievalTraceStep>> RunAsync(RetrievalContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var trace = new List<RetrievalTraceStep>();
        RetrievalDelegate chain = (_, _) => Task.CompletedTask;
        for (var index = Steps.Count - 1; index >= 0; index--)
        {
            var step = Steps[index];
            var next = chain;
            chain = (current, token) => InvokeAsync(step, current, next, trace, token);
        }

        await chain(context, cancellationToken).ConfigureAwait(false);
        return trace;
    }

    private async Task InvokeAsync(IRetrievalStep step, RetrievalContext context, RetrievalDelegate next, List<RetrievalTraceStep> trace, CancellationToken cancellationToken)
    {
        var started = _clock.GetTimestamp();
        var recorded = false;
        void Record()
        {
            if (recorded)
            {
                return;
            }

            recorded = true;
            var elapsed = _clock.GetElapsedTime(started).TotalMilliseconds;
            var run = context.Items.TryGetValue(RetrievalRun.Key, out var value) ? value as RetrievalRun : null;
            trace.Add(new RetrievalTraceStep(step.Id, step.Order, elapsed, run?.Count(context) ?? context.Candidates.Count, run?.TakeNotes() ?? []));
            _metrics.StepTook(step.Id, elapsed);
        }

        try
        {
            await step.InvokeAsync(context, (current, token) =>
            {
                Record();
                return next(current, token);
            }, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            Record();
        }
    }
}

/// <summary>
/// The metrics of retrieval (meter <c>PrismRag.Retrieval</c>): the time of a retrieval and of each step, the candidates
/// recall found, the results returned, the retrievals that returned none and the lookups of the query vectors' cache; and
/// the source of the retrieval spans (WP-9.8).
/// </summary>
internal sealed class RetrievalMetrics : IDisposable
{
    /// <summary>The meter's name, and the activity source's.</summary>
    public const string MeterName = "Prism.Rag.Retrieval";

    /// <summary>The source of the spans of retrievals.</summary>
    public static readonly System.Diagnostics.ActivitySource Source = new(MeterName);

    private readonly Meter _meter = new(MeterName);
    private readonly Histogram<double> _duration;
    private readonly Histogram<double> _step;
    private readonly Histogram<int> _candidates;
    private readonly Histogram<int> _results;
    private readonly Counter<long> _empty;
    private readonly Counter<long> _lookups;

    public RetrievalMetrics()
    {
        _duration = _meter.CreateHistogram<double>("prism.rag.retrieval.duration", "ms", "How long a retrieval took, from the question to the page of results.");
        _step = _meter.CreateHistogram<double>("prism.rag.retrieval.step.duration", "ms", "How long a step of the retrieval pipeline took, without the steps after it.");
        _candidates = _meter.CreateHistogram<int>("prism.rag.retrieval.candidates", "{chunk}", "How many candidates recall found.");
        _results = _meter.CreateHistogram<int>("prism.rag.retrieval.results", "{chunk}", "How many results a retrieval returned.");
        _empty = _meter.CreateCounter<long>("prism.rag.retrieval.empty", "{retrieval}", "Retrievals that returned no result.");
        _lookups = _meter.CreateCounter<long>("prism.rag.retrieval.cache.lookups", "{lookup}", "Lookups of the query vectors' cache, by outcome: hit, shared or miss.");
    }

    public void Took(double milliseconds) => _duration.Record(milliseconds);

    /// <summary>Counts a lookup of the query vectors' cache: <c>hit</c> in this host, <c>shared</c> in the second level, or <c>miss</c>.</summary>
    public void Lookup(string outcome) => _lookups.Add(1, new KeyValuePair<string, object?>("outcome", outcome));

    public void StepTook(string step, double milliseconds) => _step.Record(milliseconds, new KeyValuePair<string, object?>("step", step));

    public void Recalled(int candidates) => _candidates.Record(candidates);

    public void Returned(int results)
    {
        _results.Record(results);
        if (results == 0)
        {
            _empty.Add(1);
        }
    }

    public void Dispose() => _meter.Dispose();
}

/// <summary>
/// The vectors of queries (design document 06, section 5, step 8), by the embedding model and the normalised query,
/// each kept for a while (ten minutes by default); the oldest are dropped when the cache is full. With a distributed
/// cache (the <c>Cache</c> port, WP-9.6) the vectors are shared by the hosts as a second level, so a query embedded on
/// one host is not embedded again on another; the second level failing is a miss, never a failed retrieval. Callers
/// asking for a query that is being embedded wait for that embedding instead of making their own.
/// </summary>
internal sealed class QueryEmbeddingCache(PipelineOptions options, TimeProvider clock, IDistributedCache? shared = null, RetrievalMetrics? metrics = null)
{
    private readonly ConcurrentDictionary<(string Model, string Query), (DateTimeOffset Until, ReadOnlyMemory<float> Vector)> _vectors = new();
    private readonly ConcurrentDictionary<(string Model, string Query), Lazy<Task<ReadOnlyMemory<float>>>> _pending = new();

    public int Count => _vectors.Count;

    /// <summary>The key a vector is shared under: the model and a hash of the query, which may be long.</summary>
    public static string SharedKey(string model, string query) =>
        "prismrag:query-vector:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(model + "\n" + query)));

    public async Task<ReadOnlyMemory<float>> GetAsync(string model, string query, Func<CancellationToken, Task<ReadOnlyMemory<float>>> embed, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(embed);
        var key = (model, query);
        if (_vectors.TryGetValue(key, out var known) && known.Until > clock.GetUtcNow())
        {
            metrics?.Lookup("hit");
            return known.Vector;
        }

        var pending = _pending.GetOrAdd(key, _ => new Lazy<Task<ReadOnlyMemory<float>>>(() => LoadAsync(model, query, embed, cancellationToken)));
        try
        {
            return await pending.Value.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            // The caller whose embedding this was gave up; this one has not, and embeds the query itself.
            return await LoadAsync(model, query, embed, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _pending.TryRemove(KeyValuePair.Create(key, pending));
        }
    }

    private async Task<ReadOnlyMemory<float>> LoadAsync(string model, string query, Func<CancellationToken, Task<ReadOnlyMemory<float>>> embed, CancellationToken cancellationToken)
    {
        var sharedKey = SharedKey(model, query);
        var vector = await ReadSharedAsync(sharedKey, cancellationToken).ConfigureAwait(false);
        metrics?.Lookup(vector is null ? "miss" : "shared");
        if (vector is null)
        {
            vector = await embed(cancellationToken).ConfigureAwait(false);
            await WriteSharedAsync(sharedKey, vector.Value, cancellationToken).ConfigureAwait(false);
        }

        var now = clock.GetUtcNow();
        if (_vectors.Count >= options.QueryEmbeddingCapacity)
        {
            foreach (var stale in _vectors.OrderBy(entry => entry.Value.Until).Take(Math.Max(1, _vectors.Count - options.QueryEmbeddingCapacity + 1)).Select(entry => entry.Key).ToList())
            {
                _vectors.TryRemove(stale, out _);
            }
        }

        _vectors[(model, query)] = (now + options.QueryEmbeddingLifetime, vector.Value);
        return vector.Value;
    }

    private async Task<ReadOnlyMemory<float>?> ReadSharedAsync(string key, CancellationToken cancellationToken)
    {
        if (shared is null)
        {
            return null;
        }

        try
        {
            var bytes = await shared.GetAsync(key, cancellationToken).ConfigureAwait(false);
            return bytes is { Length: > 0 } && bytes.Length % sizeof(float) == 0
                ? new ReadOnlyMemory<float>(MemoryMarshal.Cast<byte, float>(bytes).ToArray())
                : (ReadOnlyMemory<float>?)null;
        }
        catch (PortException)
        {
            return null;
        }
    }

    private async Task WriteSharedAsync(string key, ReadOnlyMemory<float> vector, CancellationToken cancellationToken)
    {
        if (shared is null)
        {
            return;
        }

        try
        {
            var entry = new DistributedCacheEntryOptions { AbsoluteExpirationRelativeToNow = options.QueryEmbeddingLifetime };
            await shared.SetAsync(key, MemoryMarshal.AsBytes(vector.Span).ToArray(), entry, cancellationToken).ConfigureAwait(false);
        }
        catch (PortException)
        {
            // The next host embeds the query itself.
        }
    }
}

/// <summary>
/// Marks the query's terms in a text (FR-RET-016): the text is analysed as it was for the index, so that a stemmed form
/// or a CJK token without spaces matches its term, each matched token goes between <c>&lt;em&gt;</c> and <c>&lt;/em&gt;</c>,
/// adjacent marks are joined, and every markup character of the text itself is escaped.
/// </summary>
internal static class Highlighter
{
    public const string PreTag = "<em>";

    public const string PostTag = "</em>";

    public static string Highlight(string text, IReadOnlyCollection<string> terms, ITextAnalyzer analyzer, IReadOnlyList<string>? matched = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        ArgumentNullException.ThrowIfNull(terms);
        ArgumentNullException.ThrowIfNull(analyzer);
        var wanted = terms.Where(term => term.Length > 0).ToHashSet(StringComparer.Ordinal);
        var spans = new List<(int Start, int End)>();

        // A parent result marks the texts of the children that were found, where they stand in it whole.
        foreach (var span in (matched ?? []).Where(span => span.Length > 0))
        {
            var at = text.IndexOf(span, StringComparison.Ordinal);
            if (at >= 0)
            {
                spans.Add((at, at + span.Length));
            }
        }

        if (wanted.Count > 0)
        {
            foreach (var token in analyzer.Analyze(text, AnalysisMode.Index).Concat(analyzer.Analyze(text, AnalysisMode.Fine)))
            {
                if (wanted.Contains(token.Text) && token.Length > 0 && token.Start >= 0 && token.Start + token.Length <= text.Length)
                {
                    spans.Add((token.Start, token.Start + token.Length));
                }
            }
        }

        var merged = new List<(int Start, int End)>();
        foreach (var span in spans.OrderBy(span => span.Start).ThenByDescending(span => span.End))
        {
            if (merged.Count > 0 && span.Start <= merged[^1].End && span.Start >= merged[^1].Start)
            {
                merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, span.End));
            }
            else
            {
                merged.Add(span);
            }
        }

        var builder = new StringBuilder(text.Length + (merged.Count * (PreTag.Length + PostTag.Length)));
        var position = 0;
        foreach (var (start, end) in merged)
        {
            Escape(builder, text.AsSpan(position, start - position));
            builder.Append(PreTag);
            Escape(builder, text.AsSpan(start, end - start));
            builder.Append(PostTag);
            position = end;
        }

        Escape(builder, text.AsSpan(position));
        return builder.ToString();
    }

    private static void Escape(StringBuilder builder, ReadOnlySpan<char> text)
    {
        foreach (var character in text)
        {
            builder.Append(character switch
            {
                '&' => "&amp;",
                '<' => "&lt;",
                '>' => "&gt;",
                '"' => "&quot;",
                '\'' => "&#39;",
                _ => null,
            } ?? character.ToString());
        }
    }
}

/// <summary>Reads the fields of an index record, which a store gives back as CLR values or as JSON.</summary>
internal static class RecordFields
{
    public static string? Text(object? value) => value switch
    {
        null => null,
        string text => text,
        JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
        JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
        JsonElement element => element.GetRawText(),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture),
    };

    public static IEnumerable<object?> List(object? value) => value switch
    {
        JsonElement { ValueKind: JsonValueKind.Array } element => element.EnumerateArray().Select(item => (object?)item),
        string or null => [],
        IEnumerable items => items.Cast<object?>(),
        _ => [],
    };

    public static JsonElement? Json(object? value) => value switch
    {
        null => null,
        JsonElement { ValueKind: JsonValueKind.Null or JsonValueKind.Undefined } => null,
        JsonElement element => element.Clone(),
        _ => JsonSerializer.SerializeToElement(value),
    };
}
