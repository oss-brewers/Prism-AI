using Prism.Agents.Internal;

namespace Prism.Agents.Guardrails;

/// <summary>The guardrails of an agent (design 04, section 2; design 06, section 9): on its input, on its tool calls and on its output, each in
/// the order they were added; the approval rule a tool-call guardrail escalates to, by the guardrail's identifier; and when the output is
/// released. The guardrails are code; their identifiers, the escalation rules and the release are hashed into the agent's version. Equal by
/// value, the guardrails by reference.</summary>
public sealed record GuardrailSet
{
    private readonly IReadOnlyList<IInputGuardrail> _input = [];
    private readonly IReadOnlyList<IToolCallGuardrail> _toolCalls = [];
    private readonly IReadOnlyList<IOutputGuardrail> _output = [];
    private readonly IReadOnlyDictionary<string, ApprovalRule> _escalations = new Dictionary<string, ApprovalRule>(StringComparer.Ordinal);

    /// <summary>No guardrail.</summary>
    public static GuardrailSet None { get; } = new();

    /// <summary>The input guardrails, in order.</summary>
    public IReadOnlyList<IInputGuardrail> Input { get => _input; init => _input = Frozen.List(value); }

    /// <summary>The tool-call guardrails, in order.</summary>
    public IReadOnlyList<IToolCallGuardrail> ToolCalls { get => _toolCalls; init => _toolCalls = Frozen.List(value); }

    /// <summary>The output guardrails, in order.</summary>
    public IReadOnlyList<IOutputGuardrail> Output { get => _output; init => _output = Frozen.List(value); }

    /// <summary>The approval rule each tool-call guardrail escalates to, by the guardrail's identifier: its approvers are asked when it returns
    /// <see cref="GuardrailVerdict.Escalate"/>. A guardrail with none that escalates has its call denied.</summary>
    public IReadOnlyDictionary<string, ApprovalRule> Escalations
    {
        get => _escalations;
        init => _escalations = new Dictionary<string, ApprovalRule>(value ?? throw new ArgumentNullException(nameof(value)), StringComparer.Ordinal);
    }

    /// <summary>When the deltas of the final answer are released. Default: <see cref="OutputRelease.Streaming"/>.</summary>
    public OutputRelease Release { get; init; }

    /// <summary>Whether the set has no guardrail.</summary>
    public bool IsEmpty => Input.Count == 0 && ToolCalls.Count == 0 && Output.Count == 0;

    /// <inheritdoc />
    public bool Equals(GuardrailSet? other) =>
        other is not null && Input.SequenceEqual(other.Input) && ToolCalls.SequenceEqual(other.ToolCalls) && Output.SequenceEqual(other.Output)
        && Escalations.Count == other.Escalations.Count && Escalations.All(e => other.Escalations.TryGetValue(e.Key, out var rule) && rule.Equals(e.Value))
        && Release == other.Release;

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Input.Count, ToolCalls.Count, Output.Count, Escalations.Count, Release);
}
