using Microsoft.Extensions.Logging;

namespace Prism.Agents.Diagnostics;

/// <summary>The source-generated log messages of a run's work (design 11, section 4; OBS-3), each with a stable event id in the range of its
/// area, so that an alert can match on it: 1000 to 1099 the stepper and the end of a run, 1100 to 1199 tool calls, 1200 to 1299 context providers,
/// 1300 to 1399 the run reader. A message carries identifiers, counts, durations and codes; prompt text, tool arguments and tool results are never
/// formatted into one. The tenant, the run, the session, the agent and the step come from the scope (<see cref="RunLogScope"/>).</summary>
internal static partial class AgentLog
{
    /// <summary>The category of the messages of a run's work.</summary>
    public const string Category = "Prism.Agents.Runs";

    [LoggerMessage(EventId = 1001, EventName = "StepStarted", Level = LogLevel.Debug, Message = "Step {Step} started; replayed: {Replayed}.")]
    public static partial void StepStarted(ILogger logger, int step, bool replayed);

    [LoggerMessage(EventId = 1002, EventName = "StepCommitted", Level = LogLevel.Debug, Message = "Step {Step} was committed in {DurationMs} ms.")]
    public static partial void StepCommitted(ILogger logger, int step, double durationMs);

    [LoggerMessage(EventId = 1003, EventName = "SegmentRested", Level = LogLevel.Debug, Message = "The segment rested at step {Step}: {Rest}.")]
    public static partial void SegmentRested(ILogger logger, int step, string rest);

    [LoggerMessage(EventId = 1004, EventName = "RunEnded", Level = LogLevel.Information, Message = "The run ended {Status} ({Reason}); error code: {ErrorCode}.")]
    public static partial void RunEnded(ILogger logger, string status, string reason, string? errorCode);

    [LoggerMessage(EventId = 1005, EventName = "StepFailed", Level = LogLevel.Warning, Message = "Step {Step} failed with {ExceptionType}; the host may advance it again.")]
    public static partial void StepFailed(ILogger logger, int step, string exceptionType);

    [LoggerMessage(EventId = 1101, EventName = "ToolCallCompleted", Level = LogLevel.Debug,
        Message = "The call {CallId} of {Tool} ended {Outcome} in {DurationMs} ms; error code: {ErrorCode}.")]
    public static partial void ToolCallCompleted(ILogger logger, string callId, string tool, string outcome, double? durationMs, string? errorCode);

    [LoggerMessage(EventId = 1201, EventName = "ContextSupplied", Level = LogLevel.Debug,
        Message = "The context provider {Provider} supplied {Items} items of {Tokens} tokens; read from the journal: {Replayed}.")]
    public static partial void ContextSupplied(ILogger logger, string provider, int items, int tokens, bool replayed);

    [LoggerMessage(EventId = 1301, EventName = "StepReconstructed", Level = LogLevel.Information,
        Message = "Step {Step} of the run {Run} was reconstructed; exact: {Exact}; gaps: {Gaps}.")]
    public static partial void StepReconstructed(ILogger logger, int step, string run, bool exact, string gaps);
}
