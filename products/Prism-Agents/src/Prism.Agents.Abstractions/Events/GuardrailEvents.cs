using Prism.Agents.Guardrails;

namespace Prism.Agents.Events;

/// <summary><c>guardrail.verdict</c>: a guardrail did not simply allow what it judged (design 06, section 9; design 04, section 7.1): it changed,
/// blocked or escalated it. The reason is the guardrail's own; the content it judged is not in the event.</summary>
public sealed record GuardrailVerdictEvent : RunEvent
{
    /// <inheritdoc />
    public override string Type => "guardrail.verdict";

    /// <summary>The guardrail's identifier.</summary>
    public required string Guardrail { get; init; }

    /// <summary>What it judged: the input, a tool call or the output.</summary>
    public required GuardrailStage Stage { get; init; }

    /// <summary>The verdict: <c>change</c>, <c>block</c> or <c>escalate</c>.</summary>
    public required string Verdict { get; init; }

    /// <summary>Why, as the guardrail said, or the failure that blocked.</summary>
    public string? Reason { get; init; }

    /// <summary>The call it judged, at the tool-call stage.</summary>
    public string? CallId { get; init; }
}
