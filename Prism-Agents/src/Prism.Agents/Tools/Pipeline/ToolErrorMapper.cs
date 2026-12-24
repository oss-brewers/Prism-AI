using System.Globalization;
using Microsoft.Extensions.Logging;

namespace Prism.Agents.Tools.Pipeline;

/// <summary>What the model reads for a call that failed, and the code it is recorded with (design 06, section 4.3).</summary>
/// <param name="Message">The text the model reads.</param>
/// <param name="Code">The code recorded with the call.</param>
internal sealed record ToolFailure(string Message, string Code);

/// <summary>Makes a result of a tool's failure (design 06, section 4.3; TOOL-3). A <see cref="ToolException"/> gives the model its message,
/// which the tool's author wrote for it, and its code. A call that timed out tells the model the limit. Any other exception gives the model
/// "the tool failed" and an identifier, and goes to the log under that identifier with its detail: its message may name hosts, paths or keys,
/// and never reaches the model.</summary>
internal static class ToolErrorMapper
{
    /// <summary>The result of a failure.</summary>
    /// <param name="exception">What the call threw.</param>
    /// <param name="tool">The tool.</param>
    /// <param name="errorId">The identifier of the failure: <c>&lt;run&gt;/&lt;step&gt;/&lt;call&gt;#&lt;attempt&gt;</c>.</param>
    /// <param name="logger">Where the failure is logged.</param>
    /// <returns>What the model reads, and the code.</returns>
    public static ToolFailure Map(Exception exception, string tool, string errorId, ILogger logger)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentNullException.ThrowIfNull(logger);
        switch (exception)
        {
            case ToolTimedOutException timedOut:
                logger.LogWarning("The tool {Tool} did not return within its limit of {Limit}; error {ErrorId}.", tool, timedOut.Limit, errorId);
                return new($"The tool '{tool}' did not answer within its time limit of {Seconds(timedOut.Limit)} seconds, and it was stopped.", AgentErrorCodes.ToolFailed);
            case ToolException failed:
                logger.LogWarning(exception, "The tool {Tool} failed with its code {Code}; error {ErrorId}.", tool, failed.Code, errorId);
                return new(failed.Message, failed.Code);
            default:
                logger.LogWarning(exception, "The tool {Tool} failed; error {ErrorId}.", tool, errorId);
                return new($"The tool failed. Error {errorId}.", AgentErrorCodes.ToolFailed);
        }
    }

    private static string Seconds(TimeSpan limit) => limit.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
}
