using Microsoft.Extensions.AI;
using Prism.Agents.Guardrails;
using Prism.Agents.Hooks;
using Prism.Agents.Internal;
using Prism.Agents.Sandbox;
using Prism.Agents.Tools;
using Prism.Gateway;

namespace Prism.Agents;

/// <summary>The immutable description of an agent (design 04, section 2; AGT-1): its instructions, its model and fallbacks, its parameters,
/// tools, approval rules, structured output, limits and context. It is written with the builder of <c>AddAgent</c>, validated when it is
/// built, and versioned by the hash of its configuration (design 04, section 2.1). Equal by value.</summary>
/// <remarks>MCP servers and knowledge join the definition with the work packages that give them content (STATUS.md, section 4); handoffs
/// and delegates joined with WP-7.3 and WP-7.2.</remarks>
public sealed record AgentDefinition
{
    /// <summary>The longest name of an agent.</summary>
    public const int MaxNameLength = 64;

    private readonly IReadOnlyList<ModelRef> _fallbackModels = [];
    private readonly IReadOnlyList<ToolBinding> _tools = [];
    private readonly IReadOnlyList<AITool> _hostedTools = [];
    private readonly IReadOnlyList<string> _handoffs = [];
    private readonly IReadOnlyList<DelegateBinding> _delegates = [];

    /// <summary>The agent's name: lower-case letters, digits, hyphens and underscores, starting with a letter, at most 64 characters.</summary>
    public required string Name { get; init; }

    /// <summary>The version; when null it is derived from the configuration hash, as <c>h</c> and the hash's first twelve hexadecimal digits.</summary>
    public string? Version { get; init; }

    /// <summary>What the agent is for, for people. Not part of the configuration hash.</summary>
    public string? Description { get; init; }

    /// <summary>The instructions the model is given.</summary>
    public required string Instructions { get; init; }

    /// <summary>The model: a model of Prism Gateway (<c>connection/model</c>), a route, or the default chat model (design 05, section 3).</summary>
    public required ModelTarget Model { get; init; }

    /// <summary>The models the gateway tries, in order, after the model or its route.</summary>
    public IReadOnlyList<ModelRef> FallbackModels { get => _fallbackModels; init => _fallbackModels = Frozen.List(value); }

    /// <summary>The parameters of the model calls.</summary>
    public ModelParameters Parameters { get; init; } = new();

    /// <summary>The tools the model may call, each with its risk class.</summary>
    public IReadOnlyList<ToolBinding> Tools { get => _tools; init => _tools = Frozen.List(value); }

    /// <summary>Chooses, before each step, which of the tools the model is offered (design 06, section 6; TOOL-9); every tool when null. The
    /// selector is code, and is not in the configuration hash; what it falls back to is.</summary>
    public IToolSelector? ToolSelector { get; init; }

    /// <summary>What a step offers when the selector fails. Default: <see cref="ToolSelectorFailure.OfferNone"/>.</summary>
    public ToolSelectorFailure OnToolSelectorFailure { get; init; }

    /// <summary>The approval rules of the agent's tools.</summary>
    public ApprovalPolicy Approvals { get; init; } = ApprovalPolicy.None;

    /// <summary>The guardrails on the agent's input, tool calls and output (design 06, section 9; WP-2.8).</summary>
    public GuardrailSet Guardrails { get; init; } = GuardrailSet.None;

    /// <summary>The structured output the agent must produce; text when null.</summary>
    public OutputSchema? Output { get; init; }

    /// <summary>The limits of the agent's runs.</summary>
    public RunLimits Limits { get; init; } = RunLimits.Default;

    /// <summary>Where the context of the agent's steps comes from.</summary>
    public ContextOptions Context { get; init; } = new();

    /// <summary>The agent's own sandbox policy for its code tools, which may raise the minimum level and lower the limits and destinations of
    /// the deployment's and the tenant's, and never loosen them (design 10, section 2); theirs alone when null.</summary>
    public SandboxPolicy? Sandbox { get; init; }

    /// <summary>The tools the model's provider runs itself that the agent enables, each by name (design 05, section 10; SBX-15): a
    /// <see cref="HostedCodeInterpreterTool"/>, a <see cref="HostedWebSearchTool"/> or a <see cref="HostedMcpServerTool"/>. One is in a request
    /// only where the run's tenant permits its kind as well, and every model of the agent must offer it (WP-6.10). None by default.</summary>
    public IReadOnlyList<AITool> HostedTools { get => _hostedTools; init => _hostedTools = Frozen.List(value); }

    /// <summary>The agent's hooks before and after a run, a model call and a tool call (design 04, section 8; AGT-9); those registered for the
    /// deployment run before them. Hooks are code, and are not in the configuration hash.</summary>
    public HookSet Hooks { get; init; } = HookSet.None;

    /// <summary>The agents this one may hand the conversation to (design 04, section 10.3; ORC-1), each offered to the model as the tool
    /// <c>handoff_to_&lt;agent&gt;</c> among <see cref="Tools"/>.</summary>
    public IReadOnlyList<string> Handoffs { get => _handoffs; init => _handoffs = Frozen.List(value); }

    /// <summary>What this agent sees of the tool calls of the agents that held the conversation before it, in a session where a handoff
    /// happened. Default: <see cref="HandoffHistory.DropHandoffCalls"/>.</summary>
    public HandoffHistory HandoffHistory { get; init; }

    /// <summary>The agents this one may call as tools (design 04, section 10.2; ORC-2), each offered to the model as the tool
    /// <c>delegate_to_&lt;agent&gt;</c> among <see cref="Tools"/>.</summary>
    public IReadOnlyList<DelegateBinding> Delegates { get => _delegates; init => _delegates = Frozen.List(value); }

    /// <inheritdoc />
    public bool Equals(AgentDefinition? other) =>
        other is not null && string.Equals(Name, other.Name, StringComparison.Ordinal) && string.Equals(Version, other.Version, StringComparison.Ordinal)
        && string.Equals(Description, other.Description, StringComparison.Ordinal) && string.Equals(Instructions, other.Instructions, StringComparison.Ordinal)
        && Equals(Model, other.Model) && FallbackModels.SequenceEqual(other.FallbackModels) && Parameters.Equals(other.Parameters)
        && Tools.SequenceEqual(other.Tools) && ReferenceEquals(ToolSelector, other.ToolSelector) && OnToolSelectorFailure == other.OnToolSelectorFailure
        && Approvals.Equals(other.Approvals) && Guardrails.Equals(other.Guardrails) && Equals(Output, other.Output) && Limits.Equals(other.Limits)
        && Context.Equals(other.Context) && Equals(Sandbox, other.Sandbox) && Hooks.Equals(other.Hooks) && global::Prism.Agents.Tools.HostedTools.SequenceEqual(HostedTools, other.HostedTools)
        && Handoffs.SequenceEqual(other.Handoffs, StringComparer.Ordinal) && HandoffHistory == other.HandoffHistory && Delegates.SequenceEqual(other.Delegates);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Name, Version, Instructions, Model, Tools.Count);
}
