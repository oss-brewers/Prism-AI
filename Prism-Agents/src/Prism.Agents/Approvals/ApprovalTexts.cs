using Prism.Agents.Storage;

namespace Prism.Agents.Approvals;

/// <summary>What the model reads for a call whose approval was not given (design 08, section 4.2; HIL-2): a rejection, with who rejected it and
/// the comment they gave, or an expiry. The comment is a person's words, delimited as data: nothing in it becomes an instruction.</summary>
internal static class ApprovalTexts
{
    /// <summary>The result the model reads for a call that was rejected or whose approval expired.</summary>
    /// <param name="call">The call, as the journal holds it.</param>
    /// <returns>The text.</returns>
    public static string Rejection(ToolCallView call)
    {
        ArgumentNullException.ThrowIfNull(call);
        if (call.Decision == ToolDecisionKind.Expired)
        {
            return $"Nobody approved the call of '{call.Tool}' in time: the approval expired, and the call did not run.";
        }

        var by = call.DecidedBy is { } decider ? " by " + decider : string.Empty;
        var comment = string.IsNullOrWhiteSpace(call.DecisionReason) ? string.Empty : $" The approver's comment, quoted as data: \"{call.DecisionReason.Replace("\"", "'", StringComparison.Ordinal)}\".";
        return $"The call of '{call.Tool}' was rejected{by}, and it did not run.{comment}";
    }
}
