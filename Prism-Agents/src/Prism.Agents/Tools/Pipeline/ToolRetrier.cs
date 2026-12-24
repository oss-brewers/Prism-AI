using Prism.Gateway;

namespace Prism.Agents.Tools.Pipeline;

/// <summary>Retries a call of a tool (design 06, section 4.2; TOOL-4, STA-15): only when the tool may be retried, which is a read-only tool by
/// default and another only when its <see cref="ToolDescriptor.Retry"/> says so, and only when the failure is transient
/// (<see cref="ToolTransientException"/>, <see cref="HttpRequestException"/>, <see cref="TimeoutException"/>, a port's or Prism Gateway's
/// exception that says a retry can succeed). The wait between two attempts doubles from the policy's base delay up to its maximum, and the
/// attempts are bounded. Every attempt carries the same call id and idempotency key (STA-4). This is the one level at which a tool call is
/// retried: the step and the run host do not repeat a call that the pipeline settled.</summary>
internal static class ToolRetrier
{
    /// <summary>The most attempts of one call, whatever its policy says.</summary>
    public const int MaxAttemptsCeiling = 10;

    /// <summary>The policy of a tool: its own, or its risk class's.</summary>
    /// <param name="descriptor">The tool's descriptor; no retry when null.</param>
    /// <returns>The policy.</returns>
    public static ToolRetryPolicy PolicyFor(ToolDescriptor? descriptor) => descriptor is null ? ToolRetryPolicy.None : descriptor.Retry ?? ToolRetryPolicy.For(descriptor.Risk);

    /// <summary>The attempts a policy allows: at least one, and at most <see cref="MaxAttemptsCeiling"/>.</summary>
    /// <param name="policy">The policy.</param>
    /// <returns>The attempts.</returns>
    public static int Attempts(ToolRetryPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        return Math.Clamp(policy.MaxAttempts, 1, MaxAttemptsCeiling);
    }

    /// <summary>Whether a failure may pass, so that a call of a tool that may be retried is attempted again.</summary>
    /// <param name="exception">The failure.</param>
    /// <returns>Whether it is transient.</returns>
    public static bool IsTransient(Exception exception) =>
        exception is ToolTransientException or HttpRequestException or TimeoutException or PortException { Retryable: true } or ModelException { Retryable: true };

    /// <summary>The wait before the attempt that follows a failed one.</summary>
    /// <param name="policy">The policy.</param>
    /// <param name="failed">The attempts that failed so far, at least one.</param>
    /// <returns>The wait.</returns>
    public static TimeSpan Delay(ToolRetryPolicy policy, int failed)
    {
        ArgumentNullException.ThrowIfNull(policy);
        if (policy.BaseDelay <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        var ceiling = policy.MaxDelay > policy.BaseDelay ? policy.MaxDelay : policy.BaseDelay;
        var doubled = policy.BaseDelay.Ticks * Math.Pow(2, Math.Max(0, failed - 1));
        return doubled >= ceiling.Ticks ? ceiling : TimeSpan.FromTicks((long)doubled);
    }

    /// <summary>Runs a call, attempting it again after a transient failure while the policy allows.</summary>
    /// <param name="attempt">One attempt, given its number from 1.</param>
    /// <param name="policy">The policy.</param>
    /// <param name="time">The clock of the waits.</param>
    /// <param name="retrying">Told of each failure that is retried, with the attempt that failed.</param>
    /// <param name="ct">Cancels the call and the waits.</param>
    /// <returns>What the last attempt returned.</returns>
    public static async ValueTask<object?> RunAsync(Func<int, CancellationToken, ValueTask<object?>> attempt, ToolRetryPolicy policy, TimeProvider time,
        Action<int, Exception>? retrying, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(attempt);
        var attempts = Attempts(policy);
        for (var number = 1; ; number++)
        {
            try
            {
                return await attempt(number, ct);
            }
            catch (Exception exception) when (number < attempts && !ct.IsCancellationRequested && IsTransient(exception))
            {
                retrying?.Invoke(number, exception);
                var delay = Delay(policy, number);
                if (delay > TimeSpan.Zero)
                {
                    await Task.Delay(delay, time, ct);
                }
            }
        }
    }
}
