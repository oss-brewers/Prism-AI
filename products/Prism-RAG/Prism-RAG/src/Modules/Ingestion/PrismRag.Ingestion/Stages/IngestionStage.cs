using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Ingestion.Domain;

namespace PrismRag.Ingestion.Stages;

/// <summary>The types of the stages of ingestion, by the role each plays.</summary>
internal static class IngestionStageTypes
{
    /// <summary>Starts the document's target generation.</summary>
    public const string Begin = "begin";

    /// <summary>Reads the file into the parsed document model.</summary>
    public const string Parser = "parser";

    /// <summary>Splits by tokens, or with the chunker its settings name.</summary>
    public const string TokenChunker = "chunker.token";

    /// <summary>Splits by titles.</summary>
    public const string TitleChunker = "chunker.title";

    /// <summary>Enriches chunks with a model.</summary>
    public const string Transformer = "transformer";

    public const string Extractor = "extractor";

    /// <summary>Compiles knowledge artifacts.</summary>
    public const string Compiler = "compiler";

    /// <summary>Embeds and indexes the chunks.</summary>
    public const string Indexer = "indexer";
}

/// <summary>
/// One stage of ingestion (L05, section 2; C1.4): it takes the hand-off the stage before it left and gives the next one.
/// The stage runner runs a dataset's stages in order (<see cref="BuiltInStagePlan"/>).
/// </summary>
internal interface IIngestionStage
{
    /// <summary>The type of the stage (<c>parser</c>, <c>chunker.token</c>, ...; <see cref="IngestionStageTypes"/>).</summary>
    string NodeType { get; }

    /// <summary>Runs the stage.</summary>
    /// <param name="execution">The stage's node, settings, hand-off and services.</param>
    /// <param name="cancellationToken">Cancels the stage.</param>
    ValueTask<StageOutcome> RunAsync(StageExecution execution, CancellationToken cancellationToken);
}

/// <summary>What a stage runs with.</summary>
/// <param name="NodeId">The stage's id in its plan.</param>
/// <param name="NodeType">The stage's type.</param>
/// <param name="Config">The stage's settings.</param>
/// <param name="Services">The host's services.</param>
internal sealed record StageExecution(string NodeId, string NodeType, JsonElement Config, IServiceProvider Services)
{
    /// <summary>The hand-off of the stage before; null for the first stage, which reads <see cref="Input"/>.</summary>
    public StageHandoff? Handoff { get; init; }

    /// <summary>The run's input: the document, the generation, the configuration hash and the trigger, or a test run's sample.</summary>
    public JsonElement Input { get; init; }

    /// <summary>Where the stage reports its progress; nothing when null.</summary>
    public Func<StageProgress, CancellationToken, ValueTask>? Progress { get; init; }

    /// <summary>The stage's name (<c>parse</c>, <c>chunk</c>, ...).</summary>
    public string Stage => IngestionStages.Of(NodeType);

    /// <summary>The hand-off of the stage before, which every stage after the first needs.</summary>
    public StageHandoff RequiredHandoff => Handoff ?? throw new InvalidOperationException("No stage before this one left a hand-off; a pipeline starts with Begin.");

    /// <summary>Reports progress.</summary>
    public ValueTask ReportAsync(StageProgress progress, CancellationToken cancellationToken) =>
        Progress?.Invoke(progress, cancellationToken) ?? ValueTask.CompletedTask;
}

/// <summary>What a stage gave.</summary>
/// <param name="Handoff">The hand-off for the next stage.</param>
internal sealed record StageOutcome(StageHandoff Handoff)
{
    /// <summary>True when the stage found its result stored under its key and did not do its work again.</summary>
    public bool Reused { get; init; }

    /// <summary>The key of the stage's result (L05, section 2); null for a stage that stores none.</summary>
    public string? Key { get; init; }
}

/// <summary>A stage as a run plans it, in the order the stages run.</summary>
/// <param name="NodeId">The stage's id.</param>
/// <param name="NodeType">Its type.</param>
/// <param name="Config">Its settings.</param>
internal sealed record PlannedStage(string NodeId, string NodeType, JsonElement Config)
{
    /// <summary>The stage's name.</summary>
    public string Stage => IngestionStages.Of(NodeType);
}

/// <summary>The stages a host has, by type.</summary>
/// <param name="stages">The registered stages; the last of a node type wins, so a host or a test can replace one.</param>
internal sealed class IngestionStageRegistry(IEnumerable<IIngestionStage> stages)
{
    private readonly Dictionary<string, IIngestionStage> _byType = stages.GroupBy(stage => stage.NodeType, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);

    /// <summary>The stage that runs nodes of the type, or null.</summary>
    public IIngestionStage? Find(string nodeType) => _byType.GetValueOrDefault(nodeType);

    /// <summary>Whether every node of the plan has a stage.</summary>
    public bool Covers(IEnumerable<PlannedStage> plan) => plan.All(stage => _byType.ContainsKey(stage.NodeType));
}
