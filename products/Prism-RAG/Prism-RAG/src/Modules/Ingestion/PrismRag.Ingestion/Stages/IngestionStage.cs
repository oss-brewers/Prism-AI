using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.AI.Canvas;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Pipeline;

namespace PrismRag.Ingestion.Stages;

/// <summary>
/// One stage of ingestion (L05, section 2; C1.4): it takes the hand-off the stage before it left and gives the next one.
/// The stage runner runs the stages of a built-in pipeline in order; until the canvas leaves (C3.2), the workflow engine
/// runs the same stages through <see cref="StageNodeExecutor"/>, so that both find the same stage results.
/// </summary>
internal interface IIngestionStage
{
    /// <summary>The pipeline node type the stage runs (<c>parser</c>, <c>chunker.token</c>, ...).</summary>
    string NodeType { get; }

    /// <summary>Runs the stage.</summary>
    /// <param name="execution">The stage's node, settings, hand-off and services.</param>
    /// <param name="cancellationToken">Cancels the stage.</param>
    ValueTask<StageOutcome> RunAsync(StageExecution execution, CancellationToken cancellationToken);
}

/// <summary>What a stage runs with.</summary>
/// <param name="NodeId">The node of the pipeline the stage stands for.</param>
/// <param name="NodeType">The node's type.</param>
/// <param name="Config">The node's settings.</param>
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

/// <summary>A stage as a run plans it: a node of the pipeline, in the order the stages run.</summary>
/// <param name="NodeId">The node.</param>
/// <param name="NodeType">Its type.</param>
/// <param name="Config">Its settings.</param>
internal sealed record PlannedStage(string NodeId, string NodeType, JsonElement Config)
{
    /// <summary>The stage's name.</summary>
    public string Stage => IngestionStages.Of(NodeType);
}

/// <summary>The order of a pipeline's stages.</summary>
internal static class StageOrder
{
    /// <summary>
    /// The nodes of a pipeline from Begin along its edges; null for a pipeline that is not one line of nodes, which only
    /// the workflow engine runs.
    /// </summary>
    public static IReadOnlyList<PlannedStage>? Of(CanvasDocument canvas)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        var nodes = canvas.Nodes.ToDictionary(node => node.Id, StringComparer.Ordinal);
        var begins = canvas.Nodes.Where(node => node.Type == PipelineNodeTypes.Begin).ToList();
        if (begins.Count != 1)
        {
            return null;
        }

        var next = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var edge in canvas.Edges)
        {
            if (!next.TryAdd(edge.From, edge.To))
            {
                return null;
            }
        }

        var plan = new List<PlannedStage>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var id = begins[0].Id; id is not null; id = next.GetValueOrDefault(id))
        {
            if (!seen.Add(id) || !nodes.TryGetValue(id, out var node))
            {
                return null;
            }

            plan.Add(new PlannedStage(node.Id, node.Type, node.Config));
        }

        return plan.Count == nodes.Count ? plan : null;
    }
}

/// <summary>The stages a host has, by node type.</summary>
/// <param name="stages">The registered stages; the last of a node type wins, so a host or a test can replace one.</param>
internal sealed class IngestionStageRegistry(IEnumerable<IIngestionStage> stages)
{
    private readonly Dictionary<string, IIngestionStage> _byType = stages.GroupBy(stage => stage.NodeType, StringComparer.Ordinal).ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);

    /// <summary>The stage that runs nodes of the type, or null.</summary>
    public IIngestionStage? Find(string nodeType) => _byType.GetValueOrDefault(nodeType);

    /// <summary>Whether every node of the plan has a stage.</summary>
    public bool Covers(IEnumerable<PlannedStage> plan) => plan.All(stage => _byType.ContainsKey(stage.NodeType));
}

/// <summary>The engine that runs built-in pipelines (<c>Prism:Rag:Ingestion:Engine</c>).</summary>
internal sealed class IngestionEngineOptions
{
    /// <summary>The engine that runs the built-in pipelines: <c>stages</c> (the default), the stage runner; <c>workflow</c>, the workflow engine, until it is removed.</summary>
    public const string Key = "Prism:Rag:Ingestion:Engine";

    /// <summary>The stage runner (the default).</summary>
    public const string Stages = "stages";

    /// <summary>The workflow engine, until C3.6 removes it.</summary>
    public const string Workflow = "workflow";

    /// <summary>The engine.</summary>
    public string Engine { get; init; } = Stages;

    /// <summary>Reads the engine from the configuration.</summary>
    /// <exception cref="InvalidOperationException">The value is neither <c>stages</c> nor <c>workflow</c>.</exception>
    public static IngestionEngineOptions From(Microsoft.Extensions.Configuration.IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var engine = configuration[Key] is { Length: > 0 } value ? value.Trim() : Stages;
        return engine is Stages or Workflow
            ? new IngestionEngineOptions { Engine = engine }
            : throw new InvalidOperationException($"{Key} is '{engine}'; it is '{Stages}' or '{Workflow}'.");
    }
}
