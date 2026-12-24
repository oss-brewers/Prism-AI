namespace Prism.Agents.Tools;

/// <summary>How the tool pipeline retries a call of a tool on a transient failure (design 06, section 4.2; TOOL-4, STA-15): the attempts in
/// all, and the bounds of the backoff between them. The pipeline is the one level at which a tool call is retried.</summary>
/// <param name="MaxAttempts">The attempts in all, the first included: 1 means none is repeated.</param>
/// <param name="BaseDelay">The wait before the second attempt, doubled for each later one.</param>
/// <param name="MaxDelay">The longest wait between two attempts.</param>
public sealed record ToolRetryPolicy(int MaxAttempts, TimeSpan BaseDelay, TimeSpan MaxDelay)
{
    /// <summary>No retry: the default of a tool that changes state, because a retry of such a tool is a repeat.</summary>
    public static ToolRetryPolicy None { get; } = new(1, TimeSpan.Zero, TimeSpan.Zero);

    /// <summary>Three attempts, from half a second to five seconds apart: the default of a read-only tool.</summary>
    public static ToolRetryPolicy ReadOnlyDefault { get; } = new(3, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(5));

    /// <summary>The policy of a tool by its risk class, where the tool sets none.</summary>
    /// <param name="risk">The tool's risk class.</param>
    /// <returns><see cref="ReadOnlyDefault"/> for a read-only tool, <see cref="None"/> otherwise.</returns>
    public static ToolRetryPolicy For(ToolRisk risk) => risk == ToolRisk.ReadOnly ? ReadOnlyDefault : None;
}
