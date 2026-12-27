using System.Text.Json;

namespace Prism.Studio.Apps.Tracing;

/// <summary>A run's record for the overlay and the trace (T11.1; L09, section 3.3), assembled at read time from its component's events and records:
/// for each node its activations, the tree of steps (an agent's steps with their model calls, tool calls, retrieved passages and guardrail verdicts,
/// and the child runs of a team), the run's model calls from the gateway's ledger, and why it failed.</summary>
/// <param name="RunId">The run.</param>
/// <param name="Status">The run's status, as the run routes name it.</param>
/// <param name="Component"><c>agents</c> or <c>workflow</c>.</param>
public sealed record RunTrace(string RunId, string Status, string Component)
{
    /// <summary>Each node with its activations in order: a flow's nodes, or an agent's and its members' for an agent's run.</summary>
    public IReadOnlyList<TraceNode> Nodes { get; init; } = [];

    /// <summary>The tree of steps.</summary>
    public IReadOnlyList<TraceStep> Steps { get; init; } = [];

    /// <summary>The run's model calls with their cost, from the gateway's ledger by the run's tag; absent where the ledger could not be read.</summary>
    public IReadOnlyList<TraceModelCall>? ModelCalls { get; init; }

    /// <summary>What the run used; a cost that a price did not cover is absent, never zero.</summary>
    public TraceUsage? Usage { get; init; }

    /// <summary>Why the run failed, for a failed run.</summary>
    public TraceFailure? Failure { get; init; }

    /// <summary>Whether it was a dry run, whose nodes and tools with an effect were not executed.</summary>
    public bool DryRun { get; init; }

    /// <summary>The run's trace identifier, where the component recorded one.</summary>
    public string? TraceId { get; init; }

    /// <summary>The run in the telemetry back end, where one is configured.</summary>
    public string? TelemetryLink { get; init; }

    /// <summary>True when the caller may not read the run's content: inputs, outputs, arguments, results and messages are left out.</summary>
    public bool ContentHidden { get; init; }
}

/// <summary>A node and its activations.</summary>
/// <param name="NodeId">The node.</param>
/// <param name="Activations">Its activations, in order.</param>
public sealed record TraceNode(string NodeId, IReadOnlyList<TraceActivation> Activations);

/// <summary>One activation of a node.</summary>
/// <param name="Status"><c>running</c>, <c>completed</c>, <c>failed</c> or <c>waiting</c>.</param>
public sealed record TraceActivation(string Status)
{
    /// <summary>Its step in the run.</summary>
    public long? Step { get; init; }

    /// <summary>The port it took.</summary>
    public string? Port { get; init; }

    /// <summary>How long it ran.</summary>
    public long? DurationMs { get; init; }

    /// <summary>How many times its work was tried again.</summary>
    public int? Retries { get; init; }

    /// <summary>What it used.</summary>
    public TraceUsage? Usage { get; init; }

    /// <summary>A summary of what it was given, for a caller who may read content.</summary>
    public JsonElement? Input { get; init; }

    /// <summary>A summary of what it gave, for a caller who may read content.</summary>
    public JsonElement? Output { get; init; }

    /// <summary>True when the node has an effect and was not really executed: a dry run gave its declared result.</summary>
    public bool? DryRun { get; init; }

    /// <summary>The failure's code.</summary>
    public string? Code { get; init; }

    /// <summary>The failure's message, for a caller who may read content.</summary>
    public string? Message { get; init; }

    /// <summary>True when the node's error policy handled its failure.</summary>
    public bool? Handled { get; init; }

    /// <summary>The child run an agent node started.</summary>
    public string? ChildRunId { get; init; }
}

/// <summary>A step of the trace's tree: a node's activation, an agent's step, a model call, a tool call, a retrieval, a guardrail's verdict or a
/// child run, with its own steps.</summary>
/// <param name="Id">Its identifier within the trace.</param>
/// <param name="Kind"><c>node</c>, <c>model</c>, <c>tool</c>, <c>retrieval</c>, <c>guardrail</c> or <c>run</c>.</param>
/// <param name="Name">What a person reads.</param>
/// <param name="Status">Its status.</param>
public sealed record TraceStep(string Id, string Kind, string Name, string Status)
{
    /// <summary>The node it belongs to.</summary>
    public string? NodeId { get; init; }

    /// <summary>The run it belongs to, or that it is.</summary>
    public string? RunId { get; init; }

    /// <summary>How long it took.</summary>
    public long? DurationMs { get; init; }

    /// <summary>What it used.</summary>
    public TraceUsage? Usage { get; init; }

    /// <summary>What it was given: a tool's arguments, a node's input; for a caller who may read content.</summary>
    public JsonElement? Input { get; init; }

    /// <summary>What it gave: a tool's result, a node's output; for a caller who may read content.</summary>
    public JsonElement? Output { get; init; }

    /// <summary>How many attempts a tool call or a model call took.</summary>
    public int? Attempts { get; init; }

    /// <summary>The failure's code.</summary>
    public string? Code { get; init; }

    /// <summary>The passages a retrieval gave, with their scores.</summary>
    public IReadOnlyList<TracePassage>? Passages { get; init; }

    /// <summary>The stage of a guardrail's verdict: <c>input</c>, <c>toolCall</c> or <c>output</c>.</summary>
    public string? Stage { get; init; }

    /// <summary>True when the step had an effect that a dry run did not execute.</summary>
    public bool? DryRun { get; init; }

    /// <summary>Its steps.</summary>
    public IReadOnlyList<TraceStep>? Steps { get; init; }
}

/// <summary>A passage a retrieval gave.</summary>
/// <param name="Number">Its number, as the answer's markers name it.</param>
/// <param name="DocumentName">Its document's name.</param>
/// <param name="Score">Its relevance.</param>
public sealed record TracePassage(int Number, string DocumentName, double Score)
{
    /// <summary>The pages.</summary>
    public IReadOnlyList<int> Pages { get; init; } = [];
}

/// <summary>Tokens and cost: a cost as a decimal string with its currency (L09, section 1), absent when a price did not cover it.</summary>
public sealed record TraceUsage
{
    /// <summary>Input tokens.</summary>
    public long? InputTokens { get; init; }

    /// <summary>Output tokens.</summary>
    public long? OutputTokens { get; init; }

    /// <summary>The cost; absent when unknown.</summary>
    public string? Cost { get; init; }

    /// <summary>Its currency.</summary>
    public string? Currency { get; init; }
}

/// <summary>A model call of the run, as the gateway's ledger recorded it.</summary>
/// <param name="Id">The ledger's identifier.</param>
/// <param name="Model">The model.</param>
public sealed record TraceModelCall(string Id, string Model)
{
    /// <summary>The connection.</summary>
    public string? Connection { get; init; }

    /// <summary>The run whose tag it carries: this run, or a child's.</summary>
    public string? RunId { get; init; }

    /// <summary>The feature.</summary>
    public string? Feature { get; init; }

    /// <summary><c>Succeeded</c>, <c>Failed</c>, <c>Cancelled</c> or <c>FailedOver</c>.</summary>
    public string? Outcome { get; init; }

    /// <summary>Tokens and cost.</summary>
    public TraceUsage Usage { get; init; } = new();

    /// <summary>When it happened.</summary>
    public DateTimeOffset At { get; init; }

    /// <summary>How long it took.</summary>
    public long DurationMs { get; init; }
}

/// <summary>Why a run failed (T11.1): the failing node, the code, whether a retry can succeed, and for a refusal by policy the rule and where it is set.</summary>
/// <param name="Code">The stable code.</param>
/// <param name="Retryable">Whether running it again can succeed.</param>
public sealed record TraceFailure(string Code, bool Retryable)
{
    /// <summary>The node that failed.</summary>
    public string? NodeId { get; init; }

    /// <summary>What went wrong, for a caller who may read content.</summary>
    public string? Message { get; init; }

    /// <summary>For a refusal by policy, the rule that refused.</summary>
    public string? Rule { get; init; }

    /// <summary>For a refusal by policy, where the rule is set: <c>workspace</c>, <c>deployment</c>, the agent's own.</summary>
    public string? SetIn { get; init; }
}
