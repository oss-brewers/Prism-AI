using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.AI.Canvas;

namespace PrismRag.AI.Tests.Canvas;

/// <summary>What the stub nodes did, in order, shared by the nodes of one test.</summary>
internal sealed class StubLog
{
    public ConcurrentQueue<string> Calls { get; } = new();
}

/// <summary>
/// A node type that does nothing but record that it ran and continue on a port: the one its configuration names in
/// <c>port</c>, or the default. A configuration with <c>"fail": true</c> throws; one with <c>"advance"</c> moves the
/// clock by that many milliseconds while it runs.
/// </summary>
internal sealed class StubNodeFactory(string typeId, NodeCategory category, StubLog log, string[]? outputs = null, string? schema = null, Func<NodeDefinition, ValidationOutcome>? validate = null, TimeProvider? time = null, RunLimits? limits = null, string? idOverride = null) : IWorkflowNodeFactory
{
    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = typeId,
        DisplayName = typeId,
        Category = category,
        ConfigSchema = schema is null ? JsonSchemaDocument.Parse("""{"type":"object"}""") : JsonSchemaDocument.Parse(schema),
        Outputs = [.. (outputs ?? []).Select(name => new NodePort(name, "activation"))],
    };

    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => validate?.Invoke(node) ?? ValidationOutcome.Valid;

    public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) =>
        new StubExecutor(idOverride ?? context.ExecutorId, node, log, time, time as Microsoft.Extensions.Time.Testing.FakeTimeProvider, limits);

    private sealed class StubExecutor(string executorId, NodeDefinition node, StubLog log, TimeProvider? time, Microsoft.Extensions.Time.Testing.FakeTimeProvider? fake, RunLimits? limits)
        : NodeExecutor(executorId, node.Id, limits, time)
    {
        protected override ValueTask<NodeResult> ExecuteAsync(NodeActivation activation, IWorkflowContext context, CancellationToken cancellationToken)
        {
            log.Calls.Enqueue(node.Id);
            if (node.Config.TryGetProperty("advance", out var advance) && fake is not null)
            {
                fake.Advance(TimeSpan.FromMilliseconds(advance.GetInt32()));
            }

            if (node.Config.TryGetProperty("fail", out var fail) && fail.ValueKind == JsonValueKind.True)
            {
                throw new InvalidOperationException($"The node '{node.Id}' was told to fail.");
            }

            return new(node.Config.TryGetProperty("port", out var port) ? new NodeResult(port.GetString()!) : NodeResult.Default);
        }
    }
}

/// <summary>A catalogue of stub factories for the pipeline types and a few agent types.</summary>
internal static class Stubs
{
    public static NodeCatalog Catalog(StubLog log, TimeProvider? time = null, RunLimits? limits = null, params IWorkflowNodeFactory[] more) => new(
    [
        new StubNodeFactory(PipelineNodeTypes.Begin, NodeCategory.Shared, log, time: time, limits: limits),
        new StubNodeFactory(PipelineNodeTypes.Parser, NodeCategory.Ingestion, log, time: time, limits: limits),
        new StubNodeFactory(PipelineNodeTypes.TokenChunker, NodeCategory.Ingestion, log, time: time, limits: limits),
        new StubNodeFactory(PipelineNodeTypes.TitleChunker, NodeCategory.Ingestion, log, time: time, limits: limits),
        new StubNodeFactory(PipelineNodeTypes.Transformer, NodeCategory.Ingestion, log, time: time, limits: limits),
        new StubNodeFactory(PipelineNodeTypes.Compiler, NodeCategory.Ingestion, log, time: time, limits: limits),
        new StubNodeFactory(PipelineNodeTypes.Indexer, NodeCategory.Ingestion, log, time: time, limits: limits),
        new StubNodeFactory("switch", NodeCategory.Agent, log, outputs: ["yes", "no"], time: time, limits: limits),
        new StubNodeFactory("message", NodeCategory.Agent, log, time: time, limits: limits),
        .. more,
    ]);

    /// <summary>A canvas from its JSON, with the schema version and kind filled in when the text leaves them out.</summary>
    public static CanvasDocument Canvas(string json) => CanvasSerializer.Deserialize(json);

    public static CanvasDocument Pipeline(string nodes, string edges) => Canvas($$"""{"schemaVersion":"1.0","kind":"pipeline","nodes":[{{nodes}}],"edges":[{{edges}}]}""");

    public static CanvasDocument Agent(string nodes, string edges) => Canvas($$"""{"schemaVersion":"1.0","kind":"agent","nodes":[{{nodes}}],"edges":[{{edges}}]}""");

    public const string LinearNodes = """{"id":"begin","type":"begin"},{"id":"parse","type":"parser"},{"id":"chunk","type":"chunker.token"},{"id":"index","type":"indexer"}""";

    public const string LinearEdges = """{"from":"begin","to":"parse"},{"from":"parse","to":"chunk"},{"from":"chunk","to":"index"}""";

    /// <summary>Runs a compiled workflow in lockstep and returns its events.</summary>
    public static async Task<List<WorkflowEvent>> RunAsync(CompiledWorkflow compiled)
    {
        await using var run = await InProcessExecution.Lockstep.RunStreamingAsync(compiled.Workflow, CompiledWorkflow.Start, cancellationToken: TestContext.Current.CancellationToken);
        var events = new List<WorkflowEvent>();
        await foreach (var workflowEvent in run.WatchStreamAsync(TestContext.Current.CancellationToken))
        {
            events.Add(workflowEvent);
        }

        return events;
    }
}
