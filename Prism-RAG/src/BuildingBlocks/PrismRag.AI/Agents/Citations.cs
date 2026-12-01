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
