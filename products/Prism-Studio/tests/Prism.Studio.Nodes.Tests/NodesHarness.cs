using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;

namespace Prism.Studio.Nodes.Tests;

/// <summary>The nodes of the pack in final form, and flows of them wired and run in lockstep on a bare Agent Framework workflow (T7.1).</summary>
internal static class NodesHarness
{
    public static readonly WorkspaceId Acme = new("acme");

    public static IWorkflowNodeFactory[] FinalFactories =>
    [
        new BeginNodeFactory(), new MessageNodeFactory(), new SwitchNodeFactory(), new TextNodeFactory(), new VariableAssignerNodeFactory(),
        new VariableAggregatorNodeFactory(), new LoopNodeFactory(), new IterationNodeFactory(), new ParallelNodeFactory(), new DataOperationsNodeFactory(),
        new ListOperationsNodeFactory(),
    ];

    public static IContainerNodeCompiler[] Containers => [new LoopContainerCompiler(), new IterationContainerCompiler(), new ParallelContainerCompiler()];

    public static NodeCatalogue Catalogue { get; } = NodeCatalogue.From([BuiltInNodes.Instance]);

    // Made again on each read, so that a test that adds a type does not change another's.
    public static NodeFactories Factories => new(FinalFactories, Containers, Catalogue);

    public static string Flow(object[] nodes, object[] edges, object? variables = null) =>
        JsonSerializer.Serialize(new { schemaVersion = "2.0", kind = "flow", variables = variables ?? new { conversation = Array.Empty<object>(), environment = Array.Empty<object>() }, nodes, edges });

    public static object Begin(object? config = null) => new { id = "begin", type = "begin", config = config ?? new { mode = "conversational" } };

    public static object Node(string id, string type, object config) => new { id, type, config };

    /// <summary>A container node with its body.</summary>
    public static object Container(string id, string type, object config, object[] nodes, object[] edges) => new { id, type, config, body = new { nodes, edges } };

    public static object Edge(string from, string to, string? port = null) => port is null ? new { from, to } : new { from, to, port };

    public static CanvasDocument Read(string canvas) => CanvasReader.Read(canvas) is { IsReadable: true } reading
        ? reading.Document
        : throw new InvalidOperationException("The test's flow does not read: " + CanvasReader.Read(canvas).Problem?.Message);

    /// <summary>Runs a flow from an input; each request the run asks is answered by the function, or left unanswered when it gives null.</summary>
    public static async Task<RunResult> RunAsync(string canvas, AgentRunInput? input = null, Func<JsonElement, JsonElement?>? reply = null, IServiceProvider? services = null,
        NodeFactories? factories = null, RunActivationContext? run = null, JsonElement? start = null)
    {
        var document = Read(canvas);
        run ??= new RunActivationContext(RunId.New(TimeProvider.System), Acme, EnvironmentVariables.Empty);
        var compiled = new FlowWiring(factories ?? Factories).Wire(document, "test", Acme, services ?? NoServices.Instance, run);
        var events = new List<WorkflowEvent>();
        await using var running = await InProcessExecution.Lockstep.RunStreamingAsync(compiled.Workflow, start ?? (input ?? new AgentRunInput()).ToJson(), cancellationToken: TestContext.Current.CancellationToken);
        await foreach (var workflowEvent in running.WatchStreamAsync(TestContext.Current.CancellationToken))
        {
            events.Add(workflowEvent);
            if (workflowEvent is RequestInfoEvent request)
            {
                // A request left unanswered is where the run rests: it would wait for ever.
                if (reply?.Invoke(request.Request.Data.As<JsonElement>()) is not { } answer)
                {
                    break;
                }

                await running.SendResponseAsync(request.Request.CreateResponse(answer));
            }
        }

        return new RunResult(events);
    }

    /// <summary>The flow's results, as its result executor yielded them.</summary>
    public static IReadOnlyList<JsonElement> Results(RunResult result) =>
        [.. result.Events.OfType<WorkflowOutputEvent>().Where(output => output.Data is JsonElement).Select(output => (JsonElement)output.Data!)];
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
    public IReadOnlyList<string> Deltas => [.. Events.OfType<AgentResponseUpdateEvent>().Select(update => update.Update.Text)];

    /// <summary>The outputs a node wrote, as its trace summary has them.</summary>
    public JsonElement Outputs(string node) =>
        JsonElement.Parse(Events.OfType<NodeCompletedEvent>().Last(completed => completed.NodeId == node).Outputs ?? "null").Clone();

    /// <summary>The conversation variables the run set, the last value of each.</summary>
    public IReadOnlyDictionary<string, JsonElement> Conversation =>
        Events.OfType<ConversationVariableSetEvent>().GroupBy(set => set.Key).ToDictionary(group => group.Key, group => group.Last().Value);
}

/// <summary>A node run without the host's services.</summary>
internal sealed class NoServices : IServiceProvider
{
    public static NoServices Instance { get; } = new();

    public object? GetService(Type serviceType) => null;
}
