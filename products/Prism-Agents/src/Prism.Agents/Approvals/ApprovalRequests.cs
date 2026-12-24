using Prism.Agents.Management;
using Prism.Agents.Storage;

namespace Prism.Agents.Approvals;

/// <summary>Builds what an approver is shown (<see cref="ApprovalRequestSpec"/>; design 08, section 4.1; HIL-6) from the journal and the run's
/// record, at the moment it is asked for: the call's terms as screening wrote them, its arguments as it will run with them, and the run's agent,
/// version and user. Nothing of it is copied into a host's stores, and it is the same after a restart.</summary>
internal static class ApprovalRequests
{
    /// <summary>The request of a call that waits, or waited, for approval; null for a call that has no terms.</summary>
    /// <param name="run">The run's record.</param>
    /// <param name="call">The call, as the journal holds it.</param>
    /// <param name="withContent">Whether the caller may read the run's content: without it the arguments are left out.</param>
    /// <returns>The request, or null.</returns>
    public static ApprovalRequestSpec? Build(RunRecord run, ToolCallView call, bool withContent)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(call);
        if (call.Approval is not { } terms || call.ApprovalRef is not { } requestId)
        {
            return null;
        }

        return new ApprovalRequestSpec
        {
            RequestId = requestId,
            Subject = terms.Subject,
            Tenant = run.Tenant,
            Agent = run.AgentName,
            AgentVersion = run.AgentVersion,
            Run = run.Id,
            Step = call.Step,
            CallId = call.CallId,
            Tool = call.Tool,
            Arguments = withContent ? (call.EffectiveArguments ?? call.Arguments).Clone() : RunContent.Withheld,
            ArgumentsWithheld = !withContent,
            ArgumentsSha256 = call.ArgumentsSha256,
            Risk = call.Risk,
            RequestedFor = run.User?.ToString(),
            ExpiresAt = terms.ExpiresAt,
            Approvers = terms.Approvers,
            Rule = terms.Rule,
            Reason = terms.Reason,
        };
    }

    /// <summary>The step and call a request id names: <c>&lt;run id&gt;/&lt;step&gt;/&lt;call id&gt;</c>.</summary>
    /// <param name="run">The run the request must belong to.</param>
    /// <param name="requestId">The request id.</param>
    /// <returns>The step and the call, or null when the id names another run or is not of that form.</returns>
    public static (int Step, string CallId)? Parse(RunId run, string requestId)
    {
        ArgumentNullException.ThrowIfNull(requestId);
        var prefix = run + "/";
        if (!requestId.StartsWith(prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var rest = requestId[prefix.Length..];
        var slash = rest.IndexOf('/', StringComparison.Ordinal);
        return slash > 0 && int.TryParse(rest.AsSpan(0, slash), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var step)
            && slash < rest.Length - 1
            ? (step, rest[(slash + 1)..])
            : null;
    }
}
