using System.Globalization;
using Microsoft.Extensions.AI;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;

namespace Prism.Agents.Runtime;

/// <summary>Ends a run that repeats itself (design 04, section 6; AGT-15): when the run's last <see cref="RunLimits.RepeatedCallLimit"/> tool
/// calls are the same tool with the same arguments, the run ends with <see cref="RunEndReason.LoopDetected"/> before it asks the model again.
/// Arguments are compared in canonical form, so the order of their keys does not matter; a call with other arguments, or of another tool,
/// starts the count again. The calls are read from the session's history, which the step reads anyway, so the check costs no round trip and
/// holds across a resume.</summary>
internal static class LoopDetector
{
    /// <summary>The end of a run whose last calls repeat, or null.</summary>
    /// <param name="history">The session's messages, in order.</param>
    /// <param name="run">The run.</param>
    /// <param name="limit">The run's <see cref="RunLimits.RepeatedCallLimit"/>, at least 1.</param>
    /// <returns>The completion, or null.</returns>
    public static RunCompletion? Check(IReadOnlyList<StoredMessage> history, RunId run, int limit)
    {
        ArgumentNullException.ThrowIfNull(history);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        string? last = null;
        string? tool = null;
        var streak = 0;
        for (var i = history.Count - 1; i >= 0 && streak < limit; i--)
        {
            var message = history[i];
            if (message.Run != run || message.Step is null || !string.Equals(message.Role, ChatRole.Assistant.Value, StringComparison.Ordinal))
            {
                continue;
            }

            foreach (var call in message.ToChatMessage().Contents.OfType<FunctionCallContent>().Reverse())
            {
                var key = Key(call);
                if (last is null)
                {
                    (last, tool) = (key, call.Name);
                }
                else if (!string.Equals(key, last, StringComparison.Ordinal))
                {
                    return null;
                }

                if (++streak >= limit)
                {
                    break;
                }
            }
        }

        return streak >= limit
            ? RunBudget.Failed(RunEndReason.LoopDetected, AgentErrorCodes.RunLoopDetected,
                string.Create(CultureInfo.InvariantCulture, $"The tool '{tool}' was called {streak} times in a row with the same arguments (RepeatedCallLimit {limit})."))
            : null;
    }

    /// <summary>A call's identity for the comparison: the tool and its arguments in canonical form.</summary>
    /// <param name="call">The call.</param>
    /// <returns>The key.</returns>
    public static string Key(FunctionCallContent call)
    {
        ArgumentNullException.ThrowIfNull(call);
        return call.Name + "\u001f" + CanonicalJson.Write(StepCallScreener.Arguments(call));
    }
}
