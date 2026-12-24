using System.Globalization;
using Microsoft.Extensions.Logging;
using SecretMasker = Prism.Gateway.Hosting.SecretMasker;

namespace Prism.Agents.Tools.Pipeline;

/// <summary>What the model reads for a call that failed, and the code it is recorded with (design 06, section 4.3).</summary>
/// <param name="Message">The text the model reads.</param>
/// <param name="Code">The code recorded with the call.</param>
internal sealed record ToolFailure(string Message, string Code);

/// <summary>Makes a result of a tool's failure (design 06, section 4.3; TOOL-3). A <see cref="ToolException"/> gives the model its message,
/// which the tool's author wrote for it, and its code. A call that timed out tells the model the limit. Any other exception gives the model
/// "the tool failed" and an identifier, and goes to the log under that identifier with its detail: its message may name hosts, paths or keys,
/// and never reaches the model. An exception whose text holds a secret value revealed in the process is logged as that text masked, as the MCP
/// client's log is, and not as itself: a tool's failure may echo the credential it was given (WP-9.4, finding R-10).</summary>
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
                if (Masked(exception) is { } maskedFailure)
                {
                    logger.LogWarning("The tool {Tool} failed with its code {Code}; error {ErrorId}. {Detail}", tool, failed.Code, errorId, maskedFailure);
                }
                else
                {
                    logger.LogWarning(exception, "The tool {Tool} failed with its code {Code}; error {ErrorId}.", tool, failed.Code, errorId);
                }

                return new(failed.Message, failed.Code);
            default:
                if (Masked(exception) is { } masked)
                {
                    logger.LogWarning("The tool {Tool} failed; error {ErrorId}. {Detail}", tool, errorId, masked);
                }
                else
                {
                    logger.LogWarning(exception, "The tool {Tool} failed; error {ErrorId}.", tool, errorId);
                }

                return new($"The tool failed. Error {errorId}.", AgentErrorCodes.ToolFailed);
        }
    }

    // The exception as text, its inner exceptions and stack included, masked of every secret value revealed in the process; null when it holds
    // none, so that the exception itself is logged.
    private static string? Masked(Exception exception)
    {
        var text = exception.ToString();
        var masked = SecretMasker.Mask(text);
        return string.Equals(text, masked, StringComparison.Ordinal) ? null : masked;
    }

    private static string Seconds(TimeSpan limit) => limit.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);
}
