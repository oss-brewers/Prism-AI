using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Nodes.Context.Flows;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;
using Prism.Studio.Planes;
using Prism.Studio.Runtime.Flows;
using Prism.Studio.Stores.PostgreSql;
using StudioLedger = Prism.Studio.Effects.IRunEffectLedger;

namespace Prism.Studio.Nodes.Context.Tests;

/// <summary>A flow of the context nodes wired and run in lockstep on a bare Agent Framework workflow (T10.6), with the node pack's begin, message and
/// model, over a context plane the test gives: the fake of <c>Prism.Studio.Testing</c>, or the real plane against Prism-RAG's host.</summary>
internal static class FlowRig
{
    public static readonly string Pinned = KnowledgeRig.Pinned;

    /// <summary>The run of the tests, in acme.</summary>
    public static RunActivationContext Run(string id = "run_flow") => new(new RunId(id), KnowledgeRig.Acme, EnvironmentVariables.Empty) { InstanceId = "inst-" + id };

    public static NodeFactories Factories => new(
        [new BeginNodeFactory(), new MessageNodeFactory(), new ModelNodeFactory(), new RetrievalNodeFactory(), new AnswerNodeFactory(), new MemoryReadNodeFactory(), new MemoryWriteNodeFactory()],
        [], NodeCatalogue.From([BuiltInNodes.Instance]));

    public static string Flow(object[] nodes, object[] edges) =>
        JsonSerializer.Serialize(new { schemaVersion = "2.0", kind = "flow", variables = new { conversation = Array.Empty<object>(), environment = Array.Empty<object>() }, nodes, edges });

    /// <summary>A flow of begin and the nodes given, one after another.</summary>
    public static string Chain(params object[] nodes) =>
        Flow([Begin(), .. nodes], [.. nodes.Select((n, i) => Edge(i == 0 ? "begin" : Id(nodes[i - 1]), Id(n)))]);

    public static object Begin() => new { id = "begin", type = "begin", config = new { mode = "conversational" } };

    public static object Node(string id, string type, object config) => new { id, type, config };

    public static object Edge(string from, string to, string? port = null) => port is null ? new { from, to } : new { from, to, port };

    /// <summary>A retrieval node over the layer of the tests, as the flow compiler resolves one.</summary>
    public static object Retrieval(string id, object? extra = null, params string[] datasets) =>
        Node(id, "retrieval", Merge(new { binding = "main", retrieval = Pinned, datasets = datasets.Length == 0 ? ["ds_handbook"] : datasets }, extra));

    /// <summary>The configuration given, with another's properties over it.</summary>
    public static JsonElement Merge(object config, object? extra)
    {
        var node = JsonSerializer.SerializeToNode(config)!.AsObject();
        if (extra is not null)
        {
            foreach (var (name, value) in JsonSerializer.SerializeToNode(extra)!.AsObject().ToList())
            {
                node[name] = value?.DeepClone();
            }
        }

        return JsonSerializer.SerializeToElement(node);
    }

    /// <summary>The services of a run: the context nodes over the plane, the passages and identities given, Studio's effect ledger and the models.</summary>
    public static ServiceProvider Services(IContextPlane plane, IRunIdentities? identities = null, IRunPassages? passages = null, StudioLedger? ledger = null, INodeModels? models = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(plane);
        services.AddSingleton(passages ?? new InMemoryRunPassages());
        if (identities is not null)
        {
            services.AddSingleton(identities);
        }

        var studio = ledger ?? new InMemoryRunEffectLedger();
        services.AddSingleton(studio);
        services.AddSingleton<IRunEffectLedger>(new RunEffectLedgerAdapter(studio));
        if (models is not null)
        {
            services.AddSingleton(models);
        }

        services.AddStudioContextNodes();
        return services.BuildServiceProvider();
    }

    /// <summary>Runs a flow from an input to its end.</summary>
    public static async Task<FlowRun> RunAsync(string canvas, IServiceProvider services, AgentRunInput? input = null, RunActivationContext? run = null, JsonElement? start = null)
    {
        var reading = CanvasReader.Read(canvas);
        if (!reading.IsReadable)
        {
            throw new InvalidOperationException("The test's flow does not read: " + reading.Problem?.Message);
        }

        var compiled = new FlowWiring(Factories).Wire(reading.Document, "test", KnowledgeRig.Acme, services, run ?? Run());
        var events = new List<WorkflowEvent>();
        await using var running = await InProcessExecution.Lockstep.RunStreamingAsync(compiled.Workflow, start ?? (input ?? new AgentRunInput()).ToJson(), cancellationToken: KnowledgeRig.Ct);
        await foreach (var e in running.WatchStreamAsync(KnowledgeRig.Ct))
        {
            events.Add(e);
            if (e is RequestInfoEvent)
            {
                break;
            }
        }

        return new FlowRun(events);
    }

    /// <summary>The run's input: a question, from Ana.</summary>
    public static AgentRunInput Ask(string query, string? user = "ana", IReadOnlyList<HistoryMessage>? history = null, Guid? session = null) =>
        new() { Query = query, UserId = user, History = history ?? [], Session = session };

    private static string Id(object node) => JsonSerializer.SerializeToElement(node).GetProperty("id").GetString()!;
}

/// <summary>What a run in lockstep did.</summary>
internal sealed record FlowRun(IReadOnlyList<WorkflowEvent> Events)
{
    /// <summary>The nodes that completed, in order, with the port each took.</summary>
    public IReadOnlyList<string> Completed => [.. Events.OfType<NodeCompletedEvent>().Select(e => $"{e.NodeId}:{e.Port}")];

    /// <summary>The failures of nodes, as code: message.</summary>
    public IReadOnlyList<string> Failures => [.. Events.OfType<NodeFailedEvent>().Select(e => $"{e.Code}: {e.Message}")];

    /// <summary>The pieces of content the run streamed, in order.</summary>
    public IReadOnlyList<string> Deltas => [.. Events.OfType<AgentResponseUpdateEvent>().Select(e => e.Update.Text)];

    /// <summary>The outputs a node wrote, as its trace summary has them.</summary>
    public JsonElement Outputs(string node) => JsonElement.Parse(Events.OfType<NodeCompletedEvent>().Last(e => e.NodeId == node).Outputs ?? "null").Clone();
}

/// <summary>A model of a test: it answers each prompt by the function given, and keeps what it was asked.</summary>
internal sealed class FakeModels(Func<ModelPrompt, string> answer) : INodeModels
{
    public List<(NodeCall Call, ModelPrompt Prompt)> Calls { get; } = [];

    public ValueTask<ModelAnswer> CompleteAsync(NodeCall call, ModelPrompt prompt, CancellationToken cancellationToken)
    {
        lock (Calls)
        {
            Calls.Add((call, prompt));
        }

        return ValueTask.FromResult(new ModelAnswer(answer(prompt), null, new NodeUsage(10, 5)));
    }
}
