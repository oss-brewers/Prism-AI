using System.Text.Json;

namespace Prism.Agents.Storage;

/// <summary>The decision on a call that waited (design 02, section 6, T2; HIL-2).</summary>
public sealed record ToolCallDecision
{
    /// <summary>The call.</summary>
    public required string CallId { get; init; }

    /// <summary>The decision.</summary>
    public required ToolDecisionKind Decision { get; init; }

    /// <summary>Who decided.</summary>
    public string? DecidedBy { get; init; }

    /// <summary>Why, as the decider said: the comment of a rejection, which the model reads (HIL-2).</summary>
    public string? Reason { get; init; }

    /// <summary>The arguments an approver edited, which the call runs with.</summary>
    public JsonElement? EffectiveArguments { get; init; }

    /// <summary>When the decision was made.</summary>
    public required DateTimeOffset At { get; init; }
}
