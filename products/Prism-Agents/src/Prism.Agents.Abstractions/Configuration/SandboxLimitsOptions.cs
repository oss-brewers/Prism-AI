namespace Prism.Agents;

/// <summary>The deployment's limits of one execution in a sandbox, under <c>Prism:Agents:Sandbox:Limits</c> (design 10, section 4). Each is
/// positive; the defaults are the design's, as <see cref="Sandbox.SandboxLimits.Default"/> has them.</summary>
public sealed class SandboxLimitsOptions
{
    private const long MiB = 1024 * 1024;

    /// <summary>Processors. Default: 1.</summary>
    public double Processors { get; set; } = 1;

    /// <summary>Processor time. Default: 60 seconds.</summary>
    public TimeSpan CpuTime { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>Memory, swap included, in bytes. Default: 512 MiB.</summary>
    public long MemoryBytes { get; set; } = 512 * MiB;

    /// <summary>Processes at once. Default: 64.</summary>
    public int Processes { get; set; } = 64;

    /// <summary>The work folder, in bytes. Default: 256 MiB.</summary>
    public long WorkDiskBytes { get; set; } = 256 * MiB;

    /// <summary>The temporary folder, in bytes. Default: 64 MiB.</summary>
    public long TempDiskBytes { get; set; } = 64 * MiB;

    /// <summary>Wall-clock time of one execution. Default: 60 seconds.</summary>
    public TimeSpan WallClock { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>What is kept of each output stream, in bytes. Default: 1 MiB.</summary>
    public long OutputBytes { get; set; } = MiB;

    /// <summary>One file copied in or out, in bytes. Default: 16 MiB.</summary>
    public long FileBytes { get; set; } = 16 * MiB;

    /// <summary>The files of one execution together, in bytes. Default: 64 MiB.</summary>
    public long ExecutionFileBytes { get; set; } = 64 * MiB;

    /// <summary>How many files may be copied in, and how many copied out, for one execution. Default: 64.</summary>
    public int ExecutionFiles { get; set; } = 64;
}
