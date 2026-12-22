using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using PrismRag.AI.Canvas;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Nodes.Tests;

/// <summary>The nodes of the plugin in a catalogue, and canvases of them compiled and run in lockstep.</summary>
internal static class NodesHarness
{
    // Made again on each read: a catalogue kept for the whole run would hold the node types the first test made, and
    // mutation testing switches the code under test between tests of one run.
    public static NodeCatalog Catalog => new(
    [
        new BeginNodeFactory(), new MessageNodeFactory(), new AwaitResponseNodeFactory(), new SwitchNodeFactory(),
        new TextNodeFactory(), new VariableAssignerNodeFactory(), new VariableAggregatorNodeFactory(),
        new AgentNodeFactory(), new CategorizeNodeFactory(), new RetrievalNodeFactory(), new MemoryReadNodeFactory(), new MemoryWriteNodeFactory(),
        new LoopNodeFactory(), new IterationNodeFactory(), new ParallelNodeFactory(), new ToolNodeFactory(),
        new DataOperationsNodeFactory(), new ListOperationsNodeFactory(), new DocumentGeneratorNodeFactory(), new MultiAgentNodeFactory(),
    ], [new LoopContainerCompiler(), new IterationContainerCompiler(), new ParallelContainerCompiler()]);

    public static string Canvas(object[] nodes, object[] edges, object? variables = null) =>
        JsonSerializer.Serialize(new { schemaVersion = "1.0", kind = "agent", variables = variables ?? new { }, nodes, edges });

    public static object Begin(object? config = null) => new { id = "begin", type = "begin", config = config ?? new { mode = "conversational" } };

    public static object Node(string id, string type, object config) => new { id, type, config };

    /// <summary>A container node with its body.</summary>
    public static object Container(string id, string type, object config, object[] nodes, object[] edges) => new { id, type, config, body = new { nodes, edges } };

    public static object Edge(string from, string to, string? port = null) => port is null ? new { from, to } : new { from, to, port };

    /// <summary>Runs a canvas from an input; each request the run asks is answered by the function, or left unanswered when it gives null.</summary>
    public static async Task<RunResult> RunAsync(string canvas, AgentRunInput? input = null, Func<JsonElement, JsonElement?>? reply = null, IServiceProvider? services = null)
    {
        var workspace = WorkspaceId.New();
        var document = CanvasSerializer.Deserialize(canvas);
        var compiled = new CanvasCompiler(Catalog).CompileForRun(document, workspace, services ?? NoServices.Instance, new RunActivationContext(RunId.New(), workspace, EnvironmentVariables.Empty));
        var events = new List<WorkflowEvent>();
        await using var run = await InProcessExecution.Lockstep.RunStreamingAsync(compiled.Workflow, (input ?? new AgentRunInput()).ToJson(), cancellationToken: TestContext.Current.CancellationToken);
        await foreach (var workflowEvent in run.WatchStreamAsync(TestContext.Current.CancellationToken))
        {
            events.Add(workflowEvent);
            if (workflowEvent is RequestInfoEvent request)
            {
                // A request left unanswered is where the run rests: it would wait for ever.
                if (reply?.Invoke(request.Request.Data.As<JsonElement>()) is not { } answer)
                {
                    break;
                }

                await run.SendResponseAsync(request.Request.CreateResponse(answer));
            }
        }

        return new RunResult(events);
    }
}

/// <summary>What a run in lockstep did.</summary>
internal sealed record RunResult(IReadOnlyList<WorkflowEvent> Events)
{
    /// <summary>The nodes that completed, in order, with the port each took.</summary>
    public IReadOnlyList<string> Completed => [.. Events.OfType<NodeCompletedEvent>().Select(completed => $"{completed.NodeId}:{completed.Port}")];

    /// <summary>The failures of nodes, as code: message.</summary>
    public IReadOnlyList<string> Failures => [.. Events.OfType<NodeFailedEvent>().Select(failed => $"{failed.Code}: {failed.Message}")];

    /// <summary>The text the run streamed as content.</summary>
    public string Content => string.Concat(Deltas);

    /// <summary>The pieces of content, in order.</summary>
    public IReadOnlyList<string> Deltas => [.. Events.OfType<Microsoft.Agents.AI.Workflows.AgentResponseUpdateEvent>().Select(update => update.Update.Text)];

    /// <summary>The outputs a node wrote, as its trace summary has them.</summary>
    public JsonElement Outputs(string node) =>
        JsonDocument.Parse(Events.OfType<NodeCompletedEvent>().Last(completed => completed.NodeId == node).Outputs ?? "null").RootElement.Clone();

    /// <summary>The conversation variables the run set, the last value of each.</summary>
    public IReadOnlyDictionary<string, JsonElement> Conversation =>
        Events.OfType<ConversationVariableSetEvent>().GroupBy(set => set.Key).ToDictionary(group => group.Key, group => group.Last().Value);
}

/// <summary>A node run without the platform's services.</summary>
internal sealed class NoServices : IServiceProvider
{
    public static NoServices Instance { get; } = new();

    public object? GetService(Type serviceType) => null;
}
