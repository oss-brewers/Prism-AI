using System.Text.Json;
using Prism.Agents.Storage;
using static Prism.Agents.Diagnostics.PrismAgentsTelemetryNames;

namespace Prism.Agents.Diagnostics;

/// <summary>What the tool pipeline adds to the function-invoking client's span of a call (design 11, section 2: "the tool pipeline adds to it"),
/// with the call's metric and log record: the risk class, the verdict, the attempt and the outcome, and the error's code on a call that failed.
/// The arguments and the result reach the span only when content is captured, after the redactor. Each call is counted once, by the segment that
/// settled it: a result read back from the journal by a replayed step is not counted again.</summary>
internal static class ToolCallTelemetry
{
    /// <summary>Outcome of a call that ran and returned.</summary>
    public const string Succeeded = "succeeded";

    /// <summary>Outcome of a call that ran and failed.</summary>
    public const string Failed = "failed";

    /// <summary>Outcome of a call that screening denied.</summary>
    public const string Denied = "denied";

    /// <summary>Outcome of a call that an approver rejected.</summary>
    public const string Rejected = "rejected";

    /// <summary>Outcome of a call that a dry run did not execute.</summary>
    public const string Skipped = "skipped";

    /// <summary>Records a call that was settled.</summary>
    /// <param name="run">The run.</param>
    /// <param name="agent">The agent that made the call.</param>
    /// <param name="call">The call, as the journal holds it.</param>
    /// <param name="outcome">Its outcome.</param>
    /// <param name="attempt">The attempt that settled it; none for a call that never ran.</param>
    /// <param name="duration">How long it ran; none for a call that never ran.</param>
    /// <param name="errorCode">The code of its failure or denial.</param>
    /// <param name="arguments">The arguments it ran with, put on the span only when content is captured.</param>
    /// <param name="result">Its result, put on the span only when content is captured.</param>
    public static void Settled(RunRecord run, string agent, ToolCallView call, string outcome, int? attempt, TimeSpan? duration, string? errorCode,
        JsonElement? arguments = null, JsonElement? result = null)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(call);
        var step = StepTelemetry.Current;
        var span = AgentSpans.CurrentToolSpan();
        if (span is not null && string.Equals(span.GetTagItem(Attributes.ToolCallId) as string ?? call.CallId, call.CallId, StringComparison.Ordinal))
        {
            AgentSpans.TagRun(span, run);
            span.SetTag(Attributes.Step, call.Step);
            span.SetTag(Attributes.ToolRisk, call.Risk.ToString().ToLowerInvariant());
            span.SetTag(Attributes.ToolVerdict, call.Verdict.ToString().ToLowerInvariant());
            span.SetTag(Attributes.ToolOutcome, outcome);
            if (attempt is { } number)
            {
                span.SetTag(Attributes.ToolAttempt, number);
            }

            if (outcome is Failed)
            {
                AgentSpans.Fail(span, errorCode ?? AgentErrorCodes.ToolFailed);
            }
            else if (errorCode is not null)
            {
                span.SetTag(Attributes.ErrorCode, errorCode);
            }

            if (step?.Capture is { Enabled: true } capture)
            {
                capture.Put(span, Attributes.ToolCallArguments, arguments?.GetRawText());
                capture.Put(span, Attributes.ToolCallResult, result?.GetRawText());
            }
        }

        (step?.Metrics ?? AgentMetrics.Shared).ToolCall(run.Tenant, agent, call.Tool, outcome, duration);
        if (duration is { } ran)
        {
            step?.AddToolTime(ran);
        }

        if (step is not null)
        {
            AgentLog.ToolCallCompleted(step.Logger, call.CallId, call.Tool, outcome, duration?.TotalMilliseconds, errorCode);
        }
    }

    /// <summary>Counts the approvals a step's response asked for, once, when the response is recorded.</summary>
    /// <param name="run">The run.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="calls">The response's calls, as screened.</param>
    public static void ApprovalsRequested(RunRecord run, string agent, IEnumerable<ToolCallView> calls)
    {
        ArgumentNullException.ThrowIfNull(run);
        ArgumentNullException.ThrowIfNull(calls);
        var metrics = StepTelemetry.Current?.Metrics ?? AgentMetrics.Shared;
        foreach (var call in calls.Where(c => c.Verdict == ToolVerdict.Approval))
        {
            metrics.ApprovalRequested(run.Tenant, agent, call.Tool);
        }
    }
}
