using System.Text.Json;
using Prism.Agents.Internal;

namespace Prism.Agents.Sandbox;

/// <summary>What one execution returned (design 10, sections 1, 4 and 6). A program that fails is a result with its exit code, not an
/// exception. The output streams are bounded by the limits; a limit that was reached is named in <see cref="LimitsReached"/>.</summary>
/// <param name="ExitCode">The program's exit code.</param>
/// <param name="StandardOutput">What it wrote to its output, up to the limit.</param>
/// <param name="StandardError">What it wrote to its error stream, up to the limit.</param>
/// <param name="Result">What its <c>main</c> returned, serialised; null when it defines none.</param>
/// <param name="Duration">How long it ran.</param>
/// <param name="TimedOut">Whether it was stopped at the wall-clock limit.</param>
/// <param name="OutputTruncated">Whether a stream was cut at the output limit.</param>
public sealed record SandboxExecution(int ExitCode, string StandardOutput, string StandardError, JsonElement? Result,
    TimeSpan Duration, bool TimedOut, bool OutputTruncated)
{
    private readonly IReadOnlyList<string> _limitsReached = [];

    /// <summary>The limits that were reached, by the names of <see cref="SandboxLimits"/>, such as <c>WallClock</c> or <c>MemoryBytes</c>.</summary>
    public IReadOnlyList<string> LimitsReached { get => _limitsReached; init => _limitsReached = Frozen.List(value); }

    /// <summary>Whether what earlier executions of this sandbox kept in memory was lost before this one ran (design 10, section 3), because the
    /// sandbox was restarted at a limit or its interpreter ended; the files of the work folder remain. The <c>sessionReset</c> of protocol 1.1.</summary>
    public bool SessionReset { get; init; }
}
