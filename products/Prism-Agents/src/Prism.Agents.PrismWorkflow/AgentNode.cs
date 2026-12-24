using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Prism.Agents.Runs;
using Prism.Workflows.Abstractions;

namespace Prism.Agents.PrismWorkflow;

/// <summary>A governed agent as a node of a business workflow that a host wrote in Prism AI Workflow (design 08, section 7; PLT-1; seam S6 of
/// the suite architecture). An activation of the node starts a run of the agent as a run of its own, in the workflow instance's tenant, with the
/// instance as its parent reference; the instance waits for it on the node's port without holding a lease, a thread or a connection; and the
/// run's result is the node's output, or its failure the node's failure. The run keeps everything a run has alone: one checkpoint a step, its
/// approvals in the same queue as the workflow's own gates, its journal, its status and its events. Made by
/// <see cref="WorkflowBuildContextAgentNodeExtensions.AgentNode{TContext, TOut}"/>, and wired into the graph with
/// <see cref="WorkflowBuildContextAgentNodeExtensions.AddAgentNode"/>.</summary>
public sealed class AgentNode
{
    /// <summary>The suffix of the id of the port on which the workflow waits for the node's run: <c>&lt;name&gt;/run</c>.</summary>
    public const string PortSuffix = "/run";

    /// <summary>The suffix of the id of the node's exit: <c>&lt;name&gt;/result</c>.</summary>
    public const string ResultSuffix = "/result";

    internal AgentNode(string name, string agent, string? agentVersion, ExecutorBinding entry, ExecutorBinding port, ExecutorBinding exit)
    {
        Name = name;
        Agent = agent;
        AgentVersion = agentVersion;
        Entry = entry;
        Port = port;
        Exit = exit;
    }

    /// <summary>The node's name, which prefixes the ids of its parts: the entry <c>&lt;name&gt;</c>, the port <c>&lt;name&gt;/run</c> and the exit
    /// <c>&lt;name&gt;/result</c>.</summary>
    public string Name { get; }

    /// <summary>The agent the node runs.</summary>
    public string Agent { get; }

    /// <summary>The version of the agent the node runs, fixed with the workflow's version; the agent's current version when the activation
    /// starts its run, when null.</summary>
    public string? AgentVersion { get; }

    /// <summary>The node's entry: an edge to it delivers the workflow's context, and starts a run.</summary>
    public ExecutorBinding Entry { get; }

    /// <summary>The node's exit: it sends the node's output, made from the context and the run's result, along the edges from it.</summary>
    public ExecutorBinding Exit { get; }

    internal ExecutorBinding Port { get; }

    /// <summary>Whether a port id is the port of an agent node.</summary>
    internal static bool IsPort(string? portId) => portId is not null && portId.EndsWith(PortSuffix, StringComparison.Ordinal) && portId.Length > PortSuffix.Length;
}

/// <summary>What travels through an agent node (design 08, section 7): from the entry to the port it names the activation and its run, and
/// carries the workflow's context, which the exit gives back to the node's output with the run's result; on the way back from the port it says
/// that the run has ended. It holds no content of the run.</summary>
/// <param name="Node">The node's name.</param>
/// <param name="Run">The run the activation started.</param>
/// <param name="Ordinal">The activation's ordinal within the instance: 0 for the node's first.</param>
/// <param name="Context">The workflow's context that the activation received, as JSON.</param>
public sealed record AgentNodeSignal(string Node, string Run, int Ordinal, JsonElement Context)
{
    /// <summary>Whether the run has ended: set on the answer to the port.</summary>
    public bool Ended { get; init; }
}

/// <summary>Makes a governed agent a node of a business workflow (design 08, section 7).</summary>
public static class WorkflowBuildContextAgentNodeExtensions
{
    /// <summary>Adds an agent node to a workflow that is being built: an entry that starts a run of <paramref name="agent"/> with the input made
    /// from the context, a port on which the instance waits for the run without holding a lease, and an exit that makes the node's output from
    /// the context and the run's result. The run's identifier is derived from the instance, the node's name and the activation's ordinal, so a
    /// workflow resumed from its checkpoint re-attaches to the run it started; the run is in the instance's tenant, acts for the instance's
    /// initiator, and records the instance and the node as its parent reference. A run that does not complete is the node's failure: the instance
    /// is dead-stopped with the run's end reason and code. Wire the node with <see cref="AddAgentNode"/>.</summary>
    /// <typeparam name="TContext">What the node receives, and gives back to <paramref name="output"/>; serialisable as JSON.</typeparam>
    /// <typeparam name="TOut">What the node sends on.</typeparam>
    /// <param name="context">The build context of the workflow.</param>
    /// <param name="name">The node's name: letters, digits, <c>.</c>, <c>_</c> and <c>-</c>; unique in the workflow.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="input">The user message of the run, from what the node received.</param>
    /// <param name="output">The node's output, from what it received and the run's result.</param>
    /// <param name="agentVersion">The agent's version, fixed with the workflow's version; the current version when null.</param>
    /// <returns>The node.</returns>
    public static AgentNode AgentNode<TContext, TOut>(this WorkflowBuildContext context, string name, string agent, Func<TContext, string> input,
        Func<TContext, RunResult, TOut> output, string? agentVersion = null)
        where TContext : notnull
        where TOut : class
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(agent);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(output);
        AgentNodeLineage.CheckName(name);
        var entry = context.UngatedNode(new AgentNodeStartExecutor<TContext>(name, agent, agentVersion, input));
        var port = context.RawNode(RequestPort.Create<AgentNodeSignal, AgentNodeSignal>(name + PrismWorkflow.AgentNode.PortSuffix));
        var exit = context.UngatedNode(new AgentNodeResultExecutor<TContext, TOut>(name, output));
        return new PrismWorkflow.AgentNode(name, agent, agentVersion, entry, port, exit);
    }

    /// <summary>Wires an agent node's parts into the graph: its entry to its port, and its port to its exit. Add the edges to
    /// <see cref="PrismWorkflow.AgentNode.Entry"/> and from <see cref="PrismWorkflow.AgentNode.Exit"/> as for any node.</summary>
    /// <param name="builder">The workflow's builder.</param>
    /// <param name="node">The node.</param>
    /// <returns>The builder.</returns>
    public static WorkflowBuilder AddAgentNode(this WorkflowBuilder builder, AgentNode node)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(node);
        return builder.AddEdge(node.Entry, node.Port).AddEdge(node.Port, node.Exit);
    }
}
