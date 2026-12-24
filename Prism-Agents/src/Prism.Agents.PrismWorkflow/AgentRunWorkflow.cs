using System.Globalization;
using Microsoft.Agents.AI.Workflows;
using Prism.Agents.Hosting;
using Prism.Agents.Tools;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace Prism.Agents.PrismWorkflow;

/// <summary>The run graph of an agent's version on Prism AI Workflow (design 08, section 3.3): <c>start</c> turns the context into the first
/// signal; <c>turn</c> advances one step per superstep and loops on itself, so that every step ends at a checkpoint (STA-1); the port
/// <c>input</c> parks the run on a question to the user; <c>finish</c> yields the outcome. The three nodes are bound with <c>UngatedNode</c>, so
/// that no tenant's policy can put a gate on them; the gate declarations <c>tool:&lt;name&gt;</c> and <c>risk:&lt;class&gt;</c> receive no
/// message and exist so that a tenant can configure the policy of a tool (section 4.5). The graph is a function of the version's tool list, so it
/// is the same on every build of the version.</summary>
internal sealed class AgentRunWorkflow : IWorkflowDefinition<AgentRunContext, AgentRunOutcome>, INotifyingWorkflow
{
    /// <summary>The prefix of a run graph's workflow name: <c>agent.&lt;name&gt;</c> (design 08, section 3.2).</summary>
    public const string NamePrefix = "agent.";

    /// <summary>The ids of the graph's own nodes.</summary>
    public const string StartId = "start", TurnId = "turn", InputId = "input", FinishId = "finish";

    public AgentRunWorkflow(string agent, string version, IEnumerable<string> tools)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(agent);
        ArgumentException.ThrowIfNullOrWhiteSpace(version);
        Agent = agent;
        Name = NameOf(agent);
        Version = version;
        Tools = [.. (tools ?? []).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    public string Agent { get; }

    public string Name { get; }

    public string Version { get; }

    /// <summary>The tools of the version, each with a gate declaration.</summary>
    public IReadOnlyList<string> Tools { get; }

    public NotificationPolicy Notifications => NotificationPolicy.Default;

    /// <summary>The workflow name of an agent's runs.</summary>
    public static string NameOf(string agent) => NamePrefix + agent;

    /// <summary>The agent of a workflow name, or null for a workflow that is not a run graph.</summary>
    public static string? AgentOf(string workflowName) =>
        workflowName is not null && workflowName.StartsWith(NamePrefix, StringComparison.Ordinal) && workflowName.Length > NamePrefix.Length
            ? workflowName[NamePrefix.Length..]
            : null;

    /// <summary>Design 08, section 3.7: a run that the engine ended is dead-stopped; everything else is retried from the last checkpoint, up
    /// to the instance's attempts (STA-15). Never throws, since Prism AI Workflow dead-stops an instance whose classifier throws.</summary>
    public FailureDisposition Classify(WorkflowFailure failure) =>
        failure?.Exception is WorkflowDeadStopException ? FailureDisposition.DeadStop : FailureDisposition.Retry;

    public ValueTask<Workflow> BuildAsync(WorkflowBuildContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var start = context.UngatedNode(new RunStartExecutor());
        var turn = context.UngatedNode(new AgentTurnExecutor());
        var finish = context.UngatedNode(new RunFinishExecutor());
        var input = context.RawNode(RequestPort.Create<TurnSignal, TurnSignal>(InputId));

        // The gate declarations: listed for a tenant's policy, never sent a message (design 08, section 4.5). The author's rule is applied by
        // screening; the declared gate is autonomous until a tenant's policy is read with it (WP-4.9).
        foreach (var tool in Tools)
        {
            context.Gate<ToolPolicySubject>("tool:" + tool, gate => gate.Mode(ExecutionMode.Autonomous));
        }

        foreach (var risk in Enum.GetValues<ToolRisk>())
        {
            context.Gate<ToolPolicySubject>("risk:" + RiskName(risk), gate => gate.Mode(ExecutionMode.Autonomous));
        }

        var workflow = new WorkflowBuilder(start)
            .AddEdge(start, turn)
            .AddEdge<TurnSignal>(turn, turn, s => s is { Kind: TurnSignalKind.Advance })
            .AddEdge<TurnSignal>(turn, input, s => s is { Kind: TurnSignalKind.Input })
            .AddEdge(input, turn)
            .AddEdge<TurnSignal>(turn, finish, s => s is { Kind: TurnSignalKind.Finished })
            .WithOutputFrom(finish)
            .Build();
        return ValueTask.FromResult(workflow);
    }

    /// <summary>The name of a risk class in a policy subject, such as <c>state_changing</c>.</summary>
    public static string RiskName(ToolRisk risk) => risk switch
    {
        ToolRisk.ReadOnly => "read_only",
        ToolRisk.StateChanging => "state_changing",
        ToolRisk.Destructive => "destructive",
        _ => ((int)risk).ToString(CultureInfo.InvariantCulture),
    };
}

/// <summary>Turns the context into the first signal (design 08, section 3.3).</summary>
internal sealed class RunStartExecutor() : HostExecutor<AgentRunContext, TurnSignal>(AgentRunWorkflow.StartId)
{
    protected override ValueTask<TurnSignal> ExecuteCoreAsync(AgentRunContext input, IWorkflowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return ValueTask.FromResult(new TurnSignal(TurnSignalKind.Advance, input.Cursor, [], null));
    }
}

/// <summary>Yields the run's outcome as the instance's result (design 08, section 3.3).</summary>
internal sealed class RunFinishExecutor() : HostExecutor<TurnSignal, AgentRunOutcome>(AgentRunWorkflow.FinishId)
{
    protected override ValueTask<AgentRunOutcome> ExecuteCoreAsync(TurnSignal input, IWorkflowContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(input);
        return ValueTask.FromResult(new AgentRunOutcome(Runs.RunStatus.Completed, Runs.RunEndReason.Completed, input.Cursor.Step + 1));
    }
}
