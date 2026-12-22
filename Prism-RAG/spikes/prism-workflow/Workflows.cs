using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using Microsoft.Agents.AI;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace PrismWorkflowSpike;

/// <summary>The input of a canvas run.</summary>
public sealed record CanvasInput(string Text);

/// <summary>The result of one.</summary>
public sealed record CanvasResult(string Text);

/// <summary>A node's own event, as <c>NodeExecutor</c> raises its node events.</summary>
public sealed class NodeTouchedEvent(string executorId, object data) : ExecutorEvent(executorId, data);

/// <summary>
/// A source of canvases that exist only once someone names them, as the platform's definitions are versions in its
/// database: every name <c>canvas-…</c>, <c>agent-…</c>, <c>ask-…</c> or <c>gated-…</c> is a workflow of that shape,
/// built when it is first asked for. It counts the lookups.
/// </summary>
public sealed class CanvasSource(IChatClient? chat = null) : IWorkflowDefinitionSource
{
    public ConcurrentQueue<WorkflowLookup> Lookups { get; } = new();

    public ValueTask<ResolvedWorkflow?> FindAsync(WorkflowLookup lookup, CancellationToken cancellationToken)
    {
        Lookups.Enqueue(lookup);
        IWorkflowDefinition? definition = lookup.Name switch
        {
            var name when name.StartsWith("canvas-", StringComparison.Ordinal) => new CanvasWorkflow(name, lookup.Version ?? "1"),
            var name when name.StartsWith("agent-", StringComparison.Ordinal) => new AgentWorkflow(name, lookup.Version ?? "1", chat ?? new ScriptedChatClient()),
            var name when name.StartsWith("ask-", StringComparison.Ordinal) => new AskWorkflow(name, lookup.Version ?? "1"),
            var name when name.StartsWith("gated-", StringComparison.Ordinal) => new GatedWorkflow(name, lookup.Version ?? "1"),
            var name when name.StartsWith("prepared-", StringComparison.Ordinal) => new PreparedGateWorkflow(name, lookup.Version ?? "1"),
            _ => null,
        };
        return ValueTask.FromResult(definition is null ? null : new ResolvedWorkflow(definition) { TenantId = lookup.TenantId });
    }
}

/// <summary>
/// The shape the canvas compiler makes: a start node that raises its own event, a conditional edge, a fan-out to two
/// nodes with a barrier before the end, all raw framework executors bound with <c>Node(Executor)</c>.
/// </summary>
public sealed class CanvasWorkflow(string name, string version) : IWorkflowDefinition<CanvasInput, CanvasResult>
{
    public string Name => name;

    public string Version => version;

    public ValueTask<Workflow> BuildAsync(WorkflowBuildContext context, CancellationToken cancellationToken)
    {
        var start = context.Node(new Start("start"));
        var shortPath = context.Node(new Branch("short"));
        var longPath = context.Node(new Branch("long"));
        var left = context.Node(new Branch("left"));
        var right = context.Node(new Branch("right"));
        var end = context.Node(new End("end"));
        var workflow = new WorkflowBuilder(start)
            .AddEdge<string>(start, shortPath, text => text is { Length: < 10 })
            .AddEdge<string>(start, longPath, text => text is { Length: >= 10 })
            .AddFanOutEdge(shortPath, [left, right])
            .AddFanOutEdge(longPath, [left, right])
            .AddFanInBarrierEdge([left, right], end)
            .WithOutputFrom(end)
            .WithName(name)
            .Build();
        return ValueTask.FromResult(workflow);
    }

    private sealed class Start(string id) : Executor<CanvasInput, string>(id)
    {
        public override async ValueTask<string> HandleAsync(CanvasInput message, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            await context.AddEventAsync(new NodeTouchedEvent(Id, new { step = 1, port = "out" }), cancellationToken);
            await context.AddEventAsync(new NodeTouchedEvent(Id, new { step = 2, port = "out" }), cancellationToken);
            return message.Text;
        }
    }

    private sealed class Branch(string id) : Executor<string, string>(id)
    {
        public override async ValueTask<string> HandleAsync(string message, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            await context.AddEventAsync(new NodeTouchedEvent(Id, new { step = 3 }), cancellationToken);
            return $"{Id}:{message}";
        }
    }

    // The barrier hands on each message once both have arrived; the end joins them and yields the result.
    private sealed class End(string id) : Executor<string>(id)
    {
        private readonly List<string> _arrived = [];

        public override async ValueTask HandleAsync(string message, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            _arrived.Add(message);
            if (_arrived.Count == 2)
            {
                await context.YieldOutputAsync(new CanvasResult(string.Join(" and ", _arrived.Order(StringComparer.Ordinal))), cancellationToken);
            }
        }

        protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
            base.ConfigureProtocol(protocolBuilder).YieldsOutputTypes([typeof(CanvasResult)]);
    }
}

/// <summary>A start node and an agent the canvas runs itself, bound raw, as an agent node is. It keeps its agent's updates (1.1.0).</summary>
public sealed class AgentWorkflow(string name, string version, IChatClient chat) : IWorkflowDefinition<CanvasInput, CanvasResult>, INotifyingWorkflow
{
    public NotificationPolicy Notifications { get; } = new() { LogAgentUpdates = true };

    public string Name => name;

    public string Version => version;

    public ValueTask<Workflow> BuildAsync(WorkflowBuildContext context, CancellationToken cancellationToken)
    {
        var agent = new ChatClientAgent(chat, new ChatClientAgentOptions { Id = "writer", Name = "writer" });
        var prompt = context.Node(new Prompt("prompt"));
        var writer = context.RawNode(agent.BindAsExecutor(new AIAgentHostOptions { EmitAgentUpdateEvents = true, EmitAgentResponseEvents = true }));
        return ValueTask.FromResult(new WorkflowBuilder(prompt).AddEdge(prompt, writer).WithOutputFrom(writer).WithName(name).Build());
    }

    private sealed class Prompt(string id) : Executor<CanvasInput>(id)
    {
        public override async ValueTask HandleAsync(CanvasInput message, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            await context.SendMessageAsync(new ChatMessage(ChatRole.User, message.Text), cancellationToken: cancellationToken);
            await context.SendMessageAsync(new TurnToken(emitEvents: true), cancellationToken: cancellationToken);
        }

        protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
            base.ConfigureProtocol(protocolBuilder).SendsMessage<ChatMessage>().SendsMessage<TurnToken>();
    }
}

/// <summary>A request port, as a user-input node asks a person: the start node asks, the answer goes to the end.</summary>
public sealed class AskWorkflow(string name, string version) : IWorkflowDefinition<CanvasInput, CanvasResult>
{
    public static ConcurrentQueue<string> Asked { get; } = new();

    public string Name => name;

    public string Version => version;

    public ValueTask<Workflow> BuildAsync(WorkflowBuildContext context, CancellationToken cancellationToken)
    {
        var start = context.Node(new Ask("ask"));
        var port = context.RawNode(RequestPort.Create<string, string>("question"));
        var end = context.Node(new Answer("answer"));
        return ValueTask.FromResult(new WorkflowBuilder(start).AddEdge(start, port).AddEdge(port, end).WithOutputFrom(end).WithName(name).Build());
    }

    private sealed class Ask(string id) : Executor<CanvasInput, string>(id)
    {
        public override ValueTask<string> HandleAsync(CanvasInput message, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            Asked.Enqueue(message.Text);
            return ValueTask.FromResult($"What about {message.Text}?");
        }
    }

    private sealed class Answer(string id) : Executor<string, CanvasResult>(id)
    {
        public override ValueTask<CanvasResult> HandleAsync(string message, IWorkflowContext context, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new CanvasResult(message));
    }
}

/// <summary>A raw framework executor with a gate on it: it waits for an approval before it runs.</summary>
public sealed class GatedWorkflow(string name, string version) : IWorkflowDefinition<CanvasInput, CanvasResult>
{
    public static ConcurrentQueue<string> Ran { get; } = new();

    public string Name => name;

    public string Version => version;

    public ValueTask<Workflow> BuildAsync(WorkflowBuildContext context, CancellationToken cancellationToken)
    {
        var send = context.Node(new Send("send"), gate => gate.Mode(ExecutionMode.RequireApproval).Reason("Sends an e-mail"));
        return ValueTask.FromResult(new WorkflowBuilder(send).WithOutputFrom(send).WithName(name).Build());
    }

    private sealed class Send(string id) : Executor<CanvasInput, CanvasResult>(id)
    {
        public override ValueTask<CanvasResult> HandleAsync(CanvasInput message, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            Ran.Enqueue(message.Text);
            return ValueTask.FromResult(new CanvasResult($"sent {message.Text}"));
        }
    }
}

/// <summary>A node that runs before a gated one: does it run again when the approval lets the instance go on?</summary>
public sealed class PreparedGateWorkflow(string name, string version) : IWorkflowDefinition<CanvasInput, CanvasResult>
{
    public static ConcurrentQueue<string> Prepared { get; } = new();

    public string Name => name;

    public string Version => version;

    public ValueTask<Workflow> BuildAsync(WorkflowBuildContext context, CancellationToken cancellationToken)
    {
        var prepare = context.Node(new Prepare("prepare"));
        var send = context.Node(new Send("send"), gate => gate.Mode(ExecutionMode.RequireApproval).Reason("Sends an e-mail"));
        return ValueTask.FromResult(new WorkflowBuilder(prepare).AddEdge(prepare, send).WithOutputFrom(send).WithName(name).Build());
    }

    private sealed class Prepare(string id) : Executor<CanvasInput, string>(id)
    {
        public override ValueTask<string> HandleAsync(CanvasInput message, IWorkflowContext context, CancellationToken cancellationToken = default)
        {
            Prepared.Enqueue(message.Text);
            return ValueTask.FromResult(message.Text);
        }
    }

    private sealed class Send(string id) : Executor<string, CanvasResult>(id)
    {
        public override ValueTask<CanvasResult> HandleAsync(string message, IWorkflowContext context, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(new CanvasResult($"sent {message}"));
    }
}

/// <summary>A chat client that streams a fixed answer in pieces.</summary>
public sealed class ScriptedChatClient(params string[] pieces) : IChatClient
{
    private readonly string[] _pieces = pieces.Length == 0 ? ["The ", "answer ", "is ", "forty", "-two."] : pieces;

    public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
        Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, string.Concat(_pieces))));

    public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        foreach (var piece in _pieces)
        {
            await Task.Yield();
            yield return new ChatResponseUpdate(ChatRole.Assistant, piece) { MessageId = "m1" };
        }
    }

    public object? GetService(Type serviceType, object? serviceKey = null) => null;

    public void Dispose()
    {
    }
}
