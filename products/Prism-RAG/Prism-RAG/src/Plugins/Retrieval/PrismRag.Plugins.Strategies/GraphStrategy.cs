using System.Diagnostics;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel;

namespace PrismRag.Plugins.Strategies;

/// <summary>
/// <c>graph</c>, local mode (L08, section 4): finds the entities the question names by a pipeline search of their records,
/// follows their relations, weighs the source chunks of the entities and of their relations by the entity's relevance and
/// the relation's weight, reads the best of them back through the pipeline (so that scope, access, generations and
/// relevance to the question are applied by the one pipeline), and interleaves them with an ordinary search under its share.
/// Without a compiled graph it answers as <c>hybrid</c>, partial at <c>requirements</c>; when no entity matches, as
/// <c>hybrid</c> with a note. The global and mixed modes arrive with communities (C5.6) and read as local until then.
/// </summary>
public sealed class GraphStrategy : IRetrievalStrategy
{
    /// <summary>The strategy's identifier.</summary>
    public const string Id = "graph";

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public StrategyDescriptor Descriptor { get; } = new(Id, "Graph")
    {
        Description = "Follows the entities a question names through the compiled graph, and reads the passages of their relations beside an ordinary search.",
        Requires = StrategyRequirements.Graph,
        SettingsSchema = JsonSchemaDocument.Parse("""
            {"type":"object","properties":{
              "mode":{"enum":["local","global","mixed"],"default":"local"},
              "entityTypes":{"type":"array","items":{"type":"string"},"description":"Only entities of these types; every type when left out"},
              "entities":{"type":"integer","minimum":1,"maximum":50,"default":8,"description":"Entities found for a question"},
              "neighbours":{"type":"integer","minimum":1,"maximum":100,"default":10,"description":"Relations followed from an entity"},
              "depth":{"type":"integer","minimum":1,"maximum":2,"default":1},
              "share":{"type":"number","minimum":0,"maximum":1,"default":0.4,"description":"The share of the results that come through the graph"}
            },"additionalProperties":true}
            """),
    };

    /// <inheritdoc />
    public async Task<Result<RetrievalResponse>> RetrieveAsync(StrategyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var settings = GraphSettings.From(context.Settings);
        var clock = Stopwatch.StartNew();
        var question = context.Request.Request.Question;
        var history = context.Request.Request.History ?? [];
        var topN = context.Request.Settings.TopN;
        var navigation = context.Services?.GetService(typeof(INavigationService)) as INavigationService;
        if (navigation is null || !await navigation.HasArtifactsAsync(context.Request.Datasets, cancellationToken).ConfigureAwait(false))
        {
            context.Trace.Add(Note(clock, "The datasets have no compiled graph: answered as hybrid."));
            return await HybridAsync(context, question, history, Completeness.StoppedAt("requirements"), cancellationToken).ConfigureAwait(false);
        }

        // The entities the question names: a pipeline search of entity records.
        var entitySettings = context.Request.Settings with { Kinds = [CompiledRecords.Entity], TopN = settings.Entities, RerankCandidates = Math.Max(settings.Entities, context.Request.Settings.RerankCandidates), SimilarityThreshold = 0, RerankModel = null };
        var found = await context.Pipeline.RunAsync(new PipelineRequest(question)
        {
            Settings = entitySettings,
            ExtraFilter = settings.EntityTypes is { Count: > 0 } types ? Filter.In(IndexFields.EntityType, [.. types.Select(type => (FilterValue)type)]) : null,
        }, cancellationToken).ConfigureAwait(false);
        if (found.IsFailure)
        {
            return found.Error;
        }

        var matched = found.Value.Chunks.Select(chunk => (Chunk: chunk, Key: KeyOf(chunk.Id))).Where(entry => entry.Key is not null).Take(settings.Entities).ToList();
        if (matched.Count == 0)
        {
            context.Trace.Add(Note(clock, "No entity matched the question: answered as hybrid."));
            return await HybridAsync(context, question, history, Completeness.Complete, cancellationToken).ConfigureAwait(false);
        }

        // The entities as the caller may see them, and their relations, in parallel.
        var byKey = matched.ToDictionary(entry => entry.Key!, entry => entry.Chunk, StringComparer.Ordinal);
        var entities = await navigation.EntitiesAsync(context.Request.Datasets, null, [.. byKey.Keys], settings.Entities, cancellationToken).ConfigureAwait(false);
        var relations = (await Task.WhenAll(entities.Select(entity => navigation.RelationsAsync(entity.Dataset, entity.Key, settings.Depth, settings.Neighbours, cancellationToken))).ConfigureAwait(false))
            .SelectMany(list => list).DistinctBy(relation => (relation.From, relation.To, relation.Relation)).ToList();

        // The weighted source chunks: an entity's own at its relevance, a relation's at relevance × its share of the strongest.
        var weights = new Dictionary<string, (double Weight, string Through)>(StringComparer.Ordinal);
        void Weigh(string chunk, double weight, string through)
        {
            if (!weights.TryGetValue(chunk, out var known) || known.Weight < weight)
            {
                weights[chunk] = (weight, through);
            }
        }

        foreach (var entity in entities)
        {
            var relevance = byKey.TryGetValue(entity.Key, out var chunk) ? chunk.Relevance : 0.5;
            foreach (var source in entity.SourceChunkIds)
            {
                Weigh(source, relevance, entity.Name);
            }

            var own = relations.Where(relation => relation.From == entity.Key || relation.To == entity.Key).ToList();
            var strongest = own.Count == 0 ? 1 : Math.Max(1, own.Max(relation => relation.Weight));
            foreach (var relation in own)
            {
                foreach (var source in relation.SourceChunkIds)
                {
                    Weigh(source, relevance * (relation.Weight / strongest) / relation.Depth, Words(relation));
                }
            }
        }

        var wanted = weights.OrderByDescending(entry => entry.Value.Weight).Take((int)Math.Ceiling(settings.Share * topN * 3)).ToList();
        IReadOnlyList<RankedChunk> graphChunks = [];
        PipelineResult? read = null;
        if (wanted.Count > 0)
        {
            var readSettings = context.Request.Settings with { TopN = wanted.Count, RerankCandidates = Math.Max(wanted.Count, context.Request.Settings.RerankCandidates), SimilarityThreshold = 0, Kinds = null };
            var readBack = await context.Pipeline.RunAsync(new PipelineRequest(question)
            {
                Settings = readSettings,
                ExtraFilter = Filter.In(IndexFields.ChunkId, [.. wanted.Select(entry => (FilterValue)entry.Key)]),
            }, cancellationToken).ConfigureAwait(false);
            if (readBack.IsSuccess)
            {
                read = readBack.Value;
                graphChunks = [.. readBack.Value.Chunks
                    .Select(chunk => weights.GetValueOrDefault(chunk.Id) is var (weight, through) ? chunk with { Relevance = (0.5 * chunk.Relevance) + (0.5 * weight), Via = "entity", ViaRelation = through } : chunk)
                    .OrderByDescending(chunk => chunk.Relevance)];
            }
        }

        var hybrid = await context.Pipeline.RunAsync(new PipelineRequest(question) { History = history }, cancellationToken).ConfigureAwait(false);
        if (hybrid.IsFailure)
        {
            return hybrid.Error;
        }

        var fromGraph = graphChunks.Take((int)Math.Ceiling(settings.Share * topN)).ToList();
        var taken = fromGraph.Select(chunk => chunk.Id).ToHashSet(StringComparer.Ordinal);
        var chunks = fromGraph.Concat(hybrid.Value.Chunks.Where(chunk => !taken.Contains(chunk.Id))).Take(topN).ToList();
        var used = taken.Count == 0 ? [] : relations.Where(relation => relation.SourceChunkIds.Any(taken.Contains)).ToList();
        context.Trace.Add(Note(clock, $"graph local: {entities.Count} entities, {relations.Count} relations, {wanted.Count} source chunks weighed, {fromGraph.Count} taken"));
        var documents = chunks.Where(chunk => !chunk.Dataset.IsEmpty && !chunk.Document.IsEmpty).GroupBy(chunk => chunk.Document)
            .Select(group => new DocumentAggregate(group.Key, group.First().DocumentName, group.First().Dataset, group.Count(), group.Max(chunk => chunk.Relevance)))
            .OrderByDescending(document => document.BestScore).ToList();
        return new RetrievalResponse(chunks, documents, chunks.Count, new RetrievalTrace(hybrid.Value.Query, [.. hybrid.Value.Trace, .. read?.Trace ?? []]))
        {
            EmbeddingModel = hybrid.Value.EmbeddingModel,
            Graph = new GraphContext(entities, used),
        };
    }

    /// <summary>The entity key of an entity record's id (<c>key@dataset</c>), or null for another record.</summary>
    /// <param name="recordId">The record's id.</param>
    /// <returns>The key, or null.</returns>
    public static string? KeyOf(string recordId)
    {
        var at = recordId.AsSpan().LastIndexOf('@');
        return at > 0 && recordId.StartsWith("entity/", StringComparison.Ordinal) ? recordId[..at] : null;
    }

    private static string Words(GraphRelation relation) =>
        $"{(relation.FromName.Length > 0 ? relation.FromName : relation.From)} {relation.Relation} {(relation.ToName.Length > 0 ? relation.ToName : relation.To)}";

    private static async Task<Result<RetrievalResponse>> HybridAsync(StrategyContext context, string question, IReadOnlyList<RetrievalTurn> history, Completeness completeness, CancellationToken cancellationToken)
    {
        var run = await context.Pipeline.RunAsync(new PipelineRequest(question) { History = history }, cancellationToken).ConfigureAwait(false);
        return run.IsFailure
            ? run.Error
            : new RetrievalResponse(run.Value.Chunks, run.Value.Documents, run.Value.Total, new RetrievalTrace(run.Value.Query, run.Value.Trace)) { EmbeddingModel = run.Value.EmbeddingModel, Completeness = completeness };
    }

    private static RetrievalTraceStep Note(Stopwatch clock, string note) => new("graph", 2100, clock.Elapsed.TotalMilliseconds, 0, [note]);

    /// <summary>The strategy's settings (L08, section 4), each with its default.</summary>
    internal sealed record GraphSettings
    {
        public string Mode { get; init; } = "local";

        public IReadOnlyList<string>? EntityTypes { get; init; }

        public int Entities { get; init; } = 8;

        public int Neighbours { get; init; } = 10;

        public int Depth { get; init; } = 1;

        public double Share { get; init; } = 0.4;

        public static GraphSettings From(JsonElement section)
        {
            var settings = section.ValueKind == JsonValueKind.Object ? section.Deserialize<GraphSettings>(_json) ?? new GraphSettings() : new GraphSettings();
            return settings with
            {
                Entities = Math.Clamp(settings.Entities, 1, 50),
                Neighbours = Math.Clamp(settings.Neighbours, 1, 100),
                Depth = Math.Clamp(settings.Depth, 1, 2),
                Share = Math.Clamp(settings.Share, 0, 1),
            };
        }
    }
}
