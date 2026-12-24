using System.Text.Json;

namespace Prism.Agents.Hosting;

/// <summary>A decision on a tool call that waited (design 08, section 4.7): who made it, what it was, and the arguments an approver edited.</summary>
/// <param name="Decision">The decision.</param>
/// <param name="DecidedBy">Who decided.</param>
/// <param name="Reason">Why, where the decider said.</param>
/// <param name="EditedArguments">The arguments the call runs with, where the approver edited them.</param>
public sealed record ApprovalOutcome(ApprovalDecision Decision, string DecidedBy, string? Reason, JsonElement? EditedArguments)
{
    /// <summary>The call may run as the model asked.</summary>
    /// <param name="decidedBy">Who decided.</param>
    /// <param name="reason">Why.</param>
    /// <returns>The outcome.</returns>
    public static ApprovalOutcome Approve(string decidedBy, string? reason = null) => new(ApprovalDecision.Approved, Decider(decidedBy), reason, null);

    /// <summary>The call may run, with the arguments the approver edited.</summary>
    /// <param name="decidedBy">Who decided.</param>
    /// <param name="arguments">The arguments the call runs with.</param>
    /// <param name="reason">Why.</param>
    /// <returns>The outcome.</returns>
    public static ApprovalOutcome ApproveWithEdit(string decidedBy, JsonElement arguments, string? reason = null) =>
        new(ApprovalDecision.Approved, Decider(decidedBy), reason, arguments.Clone());

    /// <summary>The call does not run; the model is told so.</summary>
    /// <param name="decidedBy">Who decided.</param>
    /// <param name="reason">Why.</param>
    /// <returns>The outcome.</returns>
    public static ApprovalOutcome Reject(string decidedBy, string? reason = null) => new(ApprovalDecision.Rejected, Decider(decidedBy), reason, null);

    private static string Decider(string decidedBy)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(decidedBy);
        return decidedBy;
    }
}
