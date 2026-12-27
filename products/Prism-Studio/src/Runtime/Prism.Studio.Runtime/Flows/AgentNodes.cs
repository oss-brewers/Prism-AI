using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Prism.Agents.PrismWorkflow;
using Prism.Agents.Runs;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Nodes.Types;

namespace Prism.Studio.Runtime.Flows;

/// <summary>Reads an agent node's configuration.</summary>
internal static class AgentNodeConfig
{
    public static string? Text(JsonElement value, string property) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString() : null;
}

/// <summary>What a flow's agent node sends Prism-Agents' node: the user message of the run (T7.3).</summary>
/// <param name="Message">The message.</param>
public sealed record AgentNodeCall(string Message);

/// <summary>What Prism-Agents' node gives back when the run completes: its answer, its structured output and its usage (T7.3).</summary>
public sealed class AgentNodeReply
{
    /// <summary>The run.</summary>
    public string Run { get; init; } = string.Empty;

    /// <summary>The run's answer.</summary>
    public string? Text { get; init; }

    /// <summary>The run's structured output, when the agent has one.</summary>
    public JsonElement? Structured { get; init; }

    /// <summary>The model tokens the run read.</summary>
    public long InputTokens { get; init; }

    /// <summary>The model tokens the run wrote.</summary>
    public long OutputTokens { get; init; }

    /// <summary>What the run cost, where it is known.</summary>
    public decimal? Cost { get; init; }

    /// <summary>The reply of a completed run.</summary>
    public static AgentNodeReply From(RunResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        return new AgentNodeReply
        {
            Run = result.Run.Value,
            Text = result.Output,
            Structured = result.StructuredOutput,
            InputTokens = result.Usage.InputTokens,
            OutputTokens = result.Usage.OutputTokens,
            Cost = result.EstimatedCost,
        };
    }
}

/// <summary>
/// The agent node (T7.3; L05, sections 4.1 and 6): a governed run of Prism-Agents for the agent and version the plan pins, as a child run of the
/// flow's instance. This executor is the node's <c>in</c> and <c>out</c>: it renders the message (the node's <c>prompt</c>, the run's query
/// otherwise) with the conversation's history when the session is <c>shared</c>, checks the depth, and hands the message to Prism-Agents' node
/// (<see cref="AgentNodeCompiler"/>); when the run completes, it writes the answer, the structured output and the usage as the node's outputs,
/// adds the run's tokens and cost to the flow's, and takes the node's port. The run's approvals and questions park the instance on Prism-Agents'
/// port. A run that does not complete dead-stops the instance, as Prism-Agents' node does.
/// </summary>
public sealed class AgentNodeFactory() : FlowNodeFactory(TypeIdValue)
{
    /// <summary>The node type.</summary>
    public const string TypeIdValue = "agent";

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new AgentNodeExecutor(executorId, node, services);
}

/// <summary>The executor of an agent node: see <see cref="AgentNodeFactory"/>.</summary>
public sealed class AgentNodeExecutor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
{
    /// <summary>The session an agent node's run shares with the flow by default: the conversation's history goes with the message.</summary>
    public const string SharedSession = "shared";

    /// <summary>A session of the run's own: the message alone.</summary>
    public const string OwnSession = "own";

    /// <summary>The message a node sends: with the conversation's history before it when the session is shared.</summary>
    public static string Message(string prompt, JsonElement? history, bool shared)
    {
        ArgumentNullException.ThrowIfNull(prompt);
        if (!shared || history is not { ValueKind: JsonValueKind.Array } turns || turns.GetArrayLength() == 0)
        {
            return prompt;
        }

        var text = new StringBuilder("The conversation so far:\n");
        foreach (var turn in turns.EnumerateArray())
        {
            var role = turn.ValueKind == JsonValueKind.Object && turn.TryGetProperty("role", out var r) ? r.GetString() : null;
            var content = turn.ValueKind == JsonValueKind.Object && turn.TryGetProperty("content", out var c) ? c.GetString() : null;
            text.Append(CultureInfo.InvariantCulture, $"{role ?? "user"}: {content}\n");
        }

        return text.Append('\n').Append(prompt).ToString();
    }

    /// <summary>Whether a node's configuration shares the flow's session: <c>session</c> when set, otherwise <c>history</c>, true unless false.</summary>
    public static bool Shares(JsonElement config) =>
        AgentNodeConfig.Text(config, "session") is { } session
            ? !string.Equals(session, OwnSession, StringComparison.Ordinal)
            : !(config.ValueKind == JsonValueKind.Object && config.TryGetProperty("history", out var history) && history.ValueKind == JsonValueKind.False);

    /// <inheritdoc />
    protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(execution);
        FlowLimits.ChildDepth(execution.Run, Limits, NodeId);
        var prompt = AgentNodeConfig.Text(execution.Inputs, "prompt") ?? await execution.References.RenderAsync("{{sys.query}}", cancellationToken).ConfigureAwait(false);
        var shared = Shares(execution.Inputs);
        var history = shared ? await execution.Variables.GetAsync(VariableScopes.System, "history", cancellationToken).ConfigureAwait(false) : null;
        return await execution.AwaitReplyAsync(new AgentNodeCall(Message(prompt, history, shared)), AgentNodeCompiler.NameOf(NodeId), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    protected override ValueTask<NodeResult> ResumeAsync(NodeExecution execution, JsonElement reply, CancellationToken cancellationToken)
    {
        var answer = reply.Deserialize<AgentNodeReply>(JsonSerializerOptions.Web) ?? new AgentNodeReply();
        var text = JsonSerializer.SerializeToElement(answer.Text ?? string.Empty);
        var outputs = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
        {
            ["text"] = text,
            ["output"] = text,
            ["structured"] = answer.Structured ?? JsonSerializer.SerializeToElement<object?>(null),
            ["sources"] = JsonSerializer.SerializeToElement(Array.Empty<object>()),
            ["usage"] = JsonSerializer.SerializeToElement(new { run = answer.Run, inputTokens = answer.InputTokens, outputTokens = answer.OutputTokens, cost = answer.Cost }),
        };
        return ValueTask.FromResult(NodeResult.WithOutputs(outputs) with { Usage = new NodeUsage(answer.InputTokens, answer.OutputTokens) { Cost = answer.Cost } });
    }

    /// <inheritdoc />
    protected override ProtocolBuilder ConfigureProtocol(ProtocolBuilder protocolBuilder) =>
        base.ConfigureProtocol(protocolBuilder)
            .ConfigureRoutes(routes => routes.AddHandler<AgentNodeReply>((reply, context, ct) => ResumeWithAsync(JsonSerializer.SerializeToElement(reply, JsonSerializerOptions.Web), context, ct)))
            .SendsMessage<AgentNodeCall>();
}

/// <summary>
/// Compiles an agent node (T7.3; L05, section 4.1): Prism-Agents' node for the agent and version the plan pins
/// (<c>context.AgentNode</c> and <c>builder.AddAgentNode</c>), named <c>agent.&lt;node&gt;</c>, between the node's own executor, which sends it the
/// message and takes its reply. It needs Prism AI Workflow's build context: on a bare workflow an agent node cannot be built.
/// </summary>
public sealed class AgentNodeCompiler : IContainerNodeCompiler
{
    /// <inheritdoc />
    public string TypeId => AgentNodeFactory.TypeIdValue;

    /// <summary>The name of Prism-Agents' node for a flow's agent node, which prefixes its parts' ids.</summary>
    public static string NameOf(string nodeId) => "agent." + nodeId;

    /// <inheritdoc />
    public ContainerBinding Compile(ContainerCompilation compilation)
    {
        ArgumentNullException.ThrowIfNull(compilation);
        if (compilation.Attacher is not HostAttacher host)
        {
            throw new InvalidOperationException($"The agent node '{compilation.Node.Id}' runs only in a host of Prism AI Workflow with Prism-Agents.");
        }

        var config = compilation.Node.Config;
        var agent = AgentNodeConfig.Text(config, "agent") ?? throw new InvalidOperationException($"The agent node '{compilation.Node.Id}' names no agent.");
        var node = host.Context.AgentNode<AgentNodeCall, AgentNodeReply>(NameOf(compilation.Node.Id), agent, call => call.Message, (_, result) => AgentNodeReply.From(result),
            AgentNodeConfig.Text(config, "agentVersion"));
        compilation.Builder.AddAgentNode(node);
        compilation.Builder.AddEdge<AgentNodeCall>(compilation.Executor, node.Entry, call => call is not null);
        compilation.Builder.AddEdge<AgentNodeReply>(node.Exit, compilation.Executor, reply => reply is not null);
        return new ContainerBinding(compilation.Executor, compilation.Executor);
    }
}
