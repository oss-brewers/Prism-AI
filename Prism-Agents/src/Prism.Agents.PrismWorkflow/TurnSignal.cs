using System.Text.Json;
using Prism.Agents.Hosting;

namespace Prism.Agents.PrismWorkflow;

/// <summary>The one message type of every edge of the run graph (design 08, section 3.3): its kind chooses the edge, and it carries the cursor,
/// which is what a checkpoint holds (section 3.4). No executor keeps state of its own.</summary>
/// <param name="Kind">The edge it takes.</param>
/// <param name="Cursor">The step to advance next.</param>
/// <param name="ApprovalIds">Reserved for the approvals of a step; empty, since the turn parks on the approvals it raised (design 08, section
/// 4.2).</param>
/// <param name="InputRequestId">The request of a question to the user, for <see cref="TurnSignalKind.Input"/> and
/// <see cref="TurnSignalKind.Answered"/>.</param>
public sealed record TurnSignal(TurnSignalKind Kind, RunCursor Cursor, IReadOnlyList<string> ApprovalIds, string? InputRequestId)
{
    /// <summary>The user's answer, for <see cref="TurnSignalKind.Answered"/>.</summary>
    public JsonElement? Answer { get; init; }

    /// <summary>Who answered, for <see cref="TurnSignalKind.Answered"/>.</summary>
    public string? AnsweredBy { get; init; }

    /// <summary>When, for <see cref="TurnSignalKind.Answered"/>.</summary>
    public DateTimeOffset? AnsweredAt { get; init; }

    /// <summary>The question, for <see cref="TurnSignalKind.Input"/> (WP-4.10): model output, which the input-requested event carries for an
    /// interface to show as the agent's words.</summary>
    public string? Question { get; init; }

    /// <summary>When the question stops waiting, for <see cref="TurnSignalKind.Input"/>: the host's sweep then answers it with "no answer was
    /// given in time" (design 08, section 4.6). Null for a question without a time limit.</summary>
    public DateTimeOffset? ExpiresAt { get; init; }
}
