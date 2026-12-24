using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using PrismRag.AI.Canvas;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Agents;

/// <summary>
/// The sources a run's nodes retrieved, numbered across the run (FR-AGT-012): a Retrieval node registers what it hands
/// on, and an Agent node with citations on attributes its answer to them. The registry is kept in the run's state, so
/// it survives a checkpoint and a resume.
/// </summary>
public static class CitationRegistry
{
    /// <summary>The key of the registry in the run's state.</summary>
    public const string StateKey = "citations";

    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web);

    /// <summary>The sources registered so far, in the order of their numbers.</summary>
    public static async ValueTask<IReadOnlyList<SuppliedSource>> ReadAsync(IWorkflowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var stored = await context.ReadStateAsync<JsonElement>(StateKey, NodeExecutor.RunScope, cancellationToken).ConfigureAwait(false);
        return stored.ValueKind == JsonValueKind.Array
            ? [.. stored.Deserialize<List<Entry>>(_options)!.Select(entry => entry.ToSource())]
            : [];
    }

    /// <summary>Registers retrieved chunks after the sources already registered, and returns them numbered.</summary>
    public static async ValueTask<IReadOnlyList<SuppliedSource>> RegisterAsync(IWorkflowContext context, IReadOnlyList<RankedChunk> chunks, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(chunks);
        var known = await ReadAsync(context, cancellationToken).ConfigureAwait(false);
        var next = known.Count == 0 ? 1 : known.Max(source => source.Id) + 1;
        var added = chunks.Select((chunk, index) => Context.KnowledgeContextProvider.Source(next + index, chunk)).ToList();
        if (added.Count > 0)
        {
            var all = known.Concat(added).Select(Entry.From).ToList();
            await context.QueueStateUpdateAsync(StateKey, JsonSerializer.SerializeToElement(all, _options), NodeExecutor.RunScope, cancellationToken).ConfigureAwait(false);
        }

        return added;
    }

    /// <summary>Registers sources already numbered, such as those a tool collected during an Agent node's run, after those registered.</summary>
    public static async ValueTask AddAsync(IWorkflowContext context, IReadOnlyList<SuppliedSource> sources, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(sources);
        if (sources.Count == 0)
        {
            return;
        }

        var known = await ReadAsync(context, cancellationToken).ConfigureAwait(false);
        var all = known.Concat(sources.Where(source => known.All(found => found.Id != source.Id))).Select(Entry.From).ToList();
        await context.QueueStateUpdateAsync(StateKey, JsonSerializer.SerializeToElement(all, _options), NodeExecutor.RunScope, cancellationToken).ConfigureAwait(false);
    }

    // A source as the run's state keeps it: without its vector, which is not needed to cite it again.
    private sealed record Entry(int Id, string Text, string Kind, string? ChunkId, string? Document, string? DocumentName, string? Dataset, IReadOnlyList<int> Pages, double? Score, Uri? SourceUrl)
    {
        public static Entry From(SuppliedSource source) =>
            new(source.Id, source.Text, source.Kind, source.ChunkId, source.Document?.ToString(), source.DocumentName, source.Dataset?.ToString(), source.Pages, source.Score, source.SourceUrl);

        public SuppliedSource ToSource() => new(Id, Text)
        {
            Kind = Kind,
            ChunkId = ChunkId,
            Document = DocumentId.TryParse(Document, out var document) ? document : null,
            DocumentName = DocumentName,
            Dataset = DatasetId.TryParse(Dataset, out var dataset) ? dataset : null,
            Pages = Pages ?? [],
            Score = Score,
            SourceUrl = SourceUrl,
        };
    }
}

/// <summary>
/// Attributes an Agent node's answer to the sources it was given (FR-AGT-012), through the citation service, when its
/// citations are on and it was given any: its own datasets' passages when it has datasets, the run's registry otherwise.
/// </summary>
/// <param name="citations">The citation service.</param>
public sealed class AgentCitationHandler(ICitationService citations)
{
    /// <summary>The answer with its citations, or the answer alone when citations are off or there is no source.</summary>
    public async Task<CitedAnswer> AttachAsync(string answer, IReadOnlyList<SuppliedSource> sources, bool enabled, string? embeddingModel, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(answer);
        ArgumentNullException.ThrowIfNull(sources);
        if (!enabled || sources.Count == 0)
        {
            return new CitedAnswer(answer, [], []);
        }

        return await citations.AttributeAsync(answer, sources, new CitationOptions { EmbeddingModel = embeddingModel }, cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>
/// The sources the tools of one Agent node activation retrieve (FR-AGT-012), numbered after those the run already has, so
/// that a model may cite them as it cites a Retrieval node's: a retrieval tool adds its results, and the node registers
/// them in the run when it is done.
/// </summary>
/// <param name="next">The number of the first source it gives.</param>
public sealed class RunSourceCollector(int next = 1)
{
    private readonly Lock _gate = new();
    private readonly List<SuppliedSource> _sources = [];
    private int _next = Math.Max(1, next);

    /// <summary>The sources collected so far, in their numbers' order.</summary>
    public IReadOnlyList<SuppliedSource> Sources
    {
        get
        {
            lock (_gate)
            {
                return [.. _sources];
            }
        }
    }

    /// <summary>A collector numbering after the sources given.</summary>
    public static RunSourceCollector After(IReadOnlyList<SuppliedSource> known)
    {
        ArgumentNullException.ThrowIfNull(known);
        return new RunSourceCollector(known.Count == 0 ? 1 : known.Max(source => source.Id) + 1);
    }

    /// <summary>
    /// Numbers retrieved chunks and keeps them; returns them numbered. A chunk collected before keeps its number, so that
    /// a model reading it again cites it as before.
    /// </summary>
    public IReadOnlyList<SuppliedSource> Add(IReadOnlyList<RankedChunk> chunks)
    {
        ArgumentNullException.ThrowIfNull(chunks);
        lock (_gate)
        {
            var added = new List<SuppliedSource>(chunks.Count);
            foreach (var chunk in chunks)
            {
                var known = _sources.Find(source => source.ChunkId is not null && string.Equals(source.ChunkId, chunk.Id, StringComparison.Ordinal));
                if (known is null)
                {
                    known = Context.KnowledgeContextProvider.Source(_next++, chunk);
                    _sources.Add(known);
                }

                added.Add(known);
            }

            return added;
        }
    }

    /// <summary>The source collected under a number, or null.</summary>
    public SuppliedSource? Find(int id)
    {
        lock (_gate)
        {
            return _sources.Find(source => source.Id == id);
        }
    }
}
