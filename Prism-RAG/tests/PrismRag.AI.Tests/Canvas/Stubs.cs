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

    /// <summary>The inputs each node's last attempt was given, resolved.</summary>
    public ConcurrentDictionary<string, JsonElement> Inputs { get; } = new(StringComparer.Ordinal);

    /// <summary>How many attempts each node made.</summary>
    public ConcurrentDictionary<string, int> Attempts { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// A node type that does nothing but record that it ran and continue on a port: the one its configuration names in
/// <c>port</c>, or the default. Its executor is built from the node's definition, so its configuration is resolved and its
/// error policy applies. A configuration with <c>"fail": true</c> throws; one with <c>"failTimes": n</c> throws on its
/// first n attempts; one with <c>"advance"</c> moves the clock by that many milliseconds while it runs; one with
/// <c>"outputs"</c> writes the resolved value as its outputs.
/// </summary>
internal sealed class StubNodeFactory(
    string typeId,
    NodeCategory category,
    StubLog log,
    string[]? outputs = null,
    string? schema = null,
    Func<NodeDefinition, ValidationOutcome>? validate = null,
    TimeProvider? time = null,
    RunLimits? limits = null,
    string? idOverride = null,
    NodeValue[]? values = null,
    string? bodyScope = null,
    NodeValue[]? bodyValues = null) : IWorkflowNodeFactory
{
    public NodeDescriptor Descriptor { get; } = new()
    {
        TypeId = typeId,
        DisplayName = typeId,
        Category = category,
        ConfigSchema = schema is null ? JsonSchemaDocument.Parse("""{"type":"object"}""") : JsonSchemaDocument.Parse(schema),
        Outputs = [.. (outputs ?? []).Select(name => new NodePort(name, "activation"))],
        OutputValues = values ?? [],
        BodyScope = bodyScope,
        BodyValues = bodyValues ?? [],
    };

    public ValidationOutcome Validate(NodeDefinition node, GraphValidationContext graph) => validate?.Invoke(node) ?? ValidationOutcome.Valid;

    public ExecutorBinding CreateExecutor(NodeDefinition node, NodeBuildContext context) =>
        new StubExecutor(idOverride ?? context.ExecutorId, node, new StubServices(context.Services, time, limits), log, time as Microsoft.Extensions.Time.Testing.FakeTimeProvider);

    private sealed class StubExecutor(string executorId, NodeDefinition node, IServiceProvider services, StubLog log, Microsoft.Extensions.Time.Testing.FakeTimeProvider? fake)
        : NodeExecutor(executorId, node, services)
    {
        protected override ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            log.Calls.Enqueue(NodeId);
            log.Attempts.AddOrUpdate(NodeId, 1, (_, count) => count + 1);
            var inputs = execution.Inputs;
            log.Inputs[NodeId] = inputs;
            if (inputs.TryGetProperty("advance", out var advance) && fake is not null)
            {
                fake.Advance(TimeSpan.FromMilliseconds(advance.GetInt32()));
            }

            if (inputs.TryGetProperty("fail", out var fail) && fail.ValueKind == JsonValueKind.True)
            {
                throw new InvalidOperationException(inputs.TryGetProperty("message", out var message) ? message.GetString() : $"The node '{NodeId}' was told to fail.");
            }

            if (inputs.TryGetProperty("failTimes", out var times) && execution.Attempt <= times.GetInt32())
            {
                throw new InvalidOperationException($"The node '{NodeId}' failed its attempt {execution.Attempt}.");
            }

            var result = inputs.TryGetProperty("port", out var port) ? new NodeResult(port.GetString()!) : NodeResult.Default;
            return new(inputs.TryGetProperty("outputs", out var written) ? result with { Outputs = written } : result);
        }
    }

    // The services of the compiler, with the clock and the limits of the test.
    private sealed class StubServices(IServiceProvider inner, TimeProvider? time, RunLimits? limits) : IServiceProvider
    {
        public object? GetService(Type serviceType) =>
            serviceType == typeof(TimeProvider) && time is not null ? time
            : serviceType == typeof(RunLimits) && limits is not null ? limits
            : inner.GetService(serviceType);
    }
}

/// <summary>
/// A container that runs its body once in the same workflow: its own executor activates the body's entry, and each of
/// the body's last nodes activates an exit executor that continues from the container on its default port. With
/// <c>separate</c>, it compiles the body as a workflow of its own and keeps it for the test to run.
/// </summary>
internal sealed class StubContainerCompiler(string typeId, bool separate = false) : IContainerNodeCompiler
{
    public string TypeId => typeId;

    public ConcurrentDictionary<string, CompiledWorkflow> Bodies { get; } = new(StringComparer.Ordinal);

    public ContainerBinding Compile(ContainerCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        if (separate)
        {
            Bodies[compilation.Node.Id] = compilation.CompileBody();
            return new ContainerBinding(compilation.Executor, compilation.Executor);
        }

        var body = compilation.BindBody();
        ExecutorBinding exit = new ExitExecutor(compilation.ExecutorIdFor("exit"), compilation.Node.Id);
        compilation.Builder.BindExecutor(exit);
        compilation.Builder.AddEdge(compilation.Executor, body.Entry);
        foreach (var last in body.Exits)
        {
            compilation.Builder.AddEdge(last, exit);
        }

        return new ContainerBinding(compilation.Executor, exit);
    }

    private sealed class ExitExecutor(string id, string nodeId) : Executor<NodeActivation>(id)
    {
        public override ValueTask HandleAsync(NodeActivation message, IWorkflowContext context, CancellationToken cancellationToken = default) =>
            context.SendMessageAsync(new NodeActivation(nodeId, CanvasEdge.DefaultPort, message.Step), targetId: null, cancellationToken);

        protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) => base.ConfigureProtocol(protocolBuilder).SendsMessage<NodeActivation>();
    }
}

/// <summary>A catalogue of stub factories for the pipeline types and a few agent types.</summary>
internal static class Stubs
{
    public static NodeCatalog Catalog(StubLog log, TimeProvider? time = null, RunLimits? limits = null, params IWorkflowNodeFactory[] more) => Catalog(log, [], time, limits, more);

    public static NodeCatalog Catalog(StubLog log, IContainerNodeCompiler[] containers, TimeProvider? time = null, RunLimits? limits = null, params IWorkflowNodeFactory[] more) => new(
    [
        new StubNodeFactory(PipelineNodeTypes.Begin, NodeCategory.Shared, log, time: time, limits: limits),
        new StubNodeFactory(PipelineNodeTypes.Parser, NodeCategory.Ingestion, log, time: time, limits: limits),
        new StubNodeFactory(PipelineNodeTypes.TokenChunker, NodeCategory.Ingestion, log, time: time, limits: limits),
        new StubNodeFactory(PipelineNodeTypes.TitleChunker, NodeCategory.Ingestion, log, time: time, limits: limits),
        new StubNodeFactory(PipelineNodeTypes.Transformer, NodeCategory.Ingestion, log, time: time, limits: limits),
        new StubNodeFactory(PipelineNodeTypes.Compiler, NodeCategory.Ingestion, log, time: time, limits: limits),
        new StubNodeFactory(PipelineNodeTypes.Indexer, NodeCategory.Ingestion, log, time: time, limits: limits),
        new StubNodeFactory("switch", NodeCategory.Agent, log, outputs: ["yes", "no"], time: time, limits: limits),
        new StubNodeFactory("message", NodeCategory.Agent, log, time: time, limits: limits, values: [new NodeValue("content", NodeValueTypes.String), new NodeValue("error", NodeValueTypes.Object), new NodeValue("count", NodeValueTypes.Number)]),
        .. more,
    ], containers);

    /// <summary>A canvas from its JSON, with the schema version and kind filled in when the text leaves them out.</summary>
    public static CanvasDocument Canvas(string json) => CanvasSerializer.Deserialize(json);

    public static CanvasDocument Pipeline(string nodes, string edges) => Canvas($$"""{"schemaVersion":"1.0","kind":"pipeline","nodes":[{{nodes}}],"edges":[{{edges}}]}""");

    public static CanvasDocument Agent(string nodes, string edges) => Canvas($$"""{"schemaVersion":"1.0","kind":"agent","nodes":[{{nodes}}],"edges":[{{edges}}]}""");

    public static CanvasDocument Agent(string variables, string nodes, string edges) => Canvas($$"""{"schemaVersion":"1.0","kind":"agent","variables":{{variables}},"nodes":[{{nodes}}],"edges":[{{edges}}]}""");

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

    /// <summary>Runs a workflow compiled for a run in lockstep, from its JSON input, and returns its events.</summary>
    public static async Task<List<WorkflowEvent>> RunForRunAsync(CompiledWorkflow compiled, JsonElement input)
    {
        await using var run = await InProcessExecution.Lockstep.RunStreamingAsync(compiled.Workflow, input, cancellationToken: TestContext.Current.CancellationToken);
        var events = new List<WorkflowEvent>();
        await foreach (var workflowEvent in run.WatchStreamAsync(TestContext.Current.CancellationToken))
        {
            events.Add(workflowEvent);
        }

        return events;
    }

    /// <summary>The ids of the nodes that completed, in order, with the port each took.</summary>
    public static IEnumerable<string> Completed(IEnumerable<WorkflowEvent> events) =>
        events.OfType<NodeCompletedEvent>().Select(completed => $"{completed.NodeId}:{completed.Port}");
}
