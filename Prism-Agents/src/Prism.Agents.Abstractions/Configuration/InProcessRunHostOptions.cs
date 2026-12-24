namespace Prism.Agents;

/// <summary>The settings of the in-process run host, under <c>Prism:Agents:RunHost:InProcess</c> (design 08, section 2; STA-11). It holds
/// runs in memory and gives no durability.</summary>
public sealed class InProcessRunHostOptions
{
    /// <summary>The most stored events kept for one run; past it the oldest are dropped, and a reader that asks for them is told of the gap.
    /// Default: 10,000.</summary>
    public int EventLogCapacity { get; set; } = 10_000;

    /// <summary>How long a run's events and state are kept after it ends, for a late reader. Default: 5 minutes.</summary>
    public TimeSpan FinishedRetention { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The events one reader may fall behind before it slows its own run (design 04, section 7.2). Default: 1,024.</summary>
    public int ReaderBufferCapacity { get; set; } = 1_024;

    /// <summary>The attempts at a step whose advance failed as a failure of the host, such as a store that could not be reached, before the
    /// run ends with <c>host.retries_exhausted</c>. Default: 3.</summary>
    public int MaxAttempts { get; set; } = 3;

    /// <summary>The wait before a step is advanced again after such a failure; it doubles with each attempt. Default: 1 second.</summary>
    public TimeSpan RetryDelay { get; set; } = TimeSpan.FromSeconds(1);

    /// <summary>The name of this process in the commits it writes; the machine's name and the process's identifier when null.</summary>
    public string? HostInstance { get; set; }
}
