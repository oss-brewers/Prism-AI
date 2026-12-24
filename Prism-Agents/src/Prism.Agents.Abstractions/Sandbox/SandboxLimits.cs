namespace Prism.Agents.Sandbox;

/// <summary>The limits of one execution in a sandbox (design 10, section 4; SBX-6). Each is finite. The deployment sets them
/// (<c>Prism:Agents:Sandbox:Limits</c>); a tenant's or an agent's policy may lower them and never raise them.</summary>
public sealed record SandboxLimits
{
    private const long MiB = 1024 * 1024;

    /// <summary>The design's defaults: one processor, 60 seconds of processor time, 512 MiB of memory, 64 processes, 256 MiB of work folder,
    /// 64 MiB of temporary folder, 60 seconds of wall-clock time, 1 MiB of each output stream, 16 MiB a file, 64 MiB of files an execution and
    /// 64 files an execution.</summary>
    public static SandboxLimits Default { get; } = new();

    /// <summary>Processors. Default: 1.</summary>
    public double Processors { get; init; } = 1;

    /// <summary>Processor time of the sandbox's processes. Default: 60 seconds.</summary>
    public TimeSpan CpuTime { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>Memory, swap included. Default: 512 MiB.</summary>
    public long MemoryBytes { get; init; } = 512 * MiB;

    /// <summary>Processes at once. Default: 64.</summary>
    public int Processes { get; init; } = 64;

    /// <summary>The work folder. Default: 256 MiB.</summary>
    public long WorkDiskBytes { get; init; } = 256 * MiB;

    /// <summary>The temporary folder. Default: 64 MiB.</summary>
    public long TempDiskBytes { get; init; } = 64 * MiB;

    /// <summary>Wall-clock time of one execution; the provider stops the program at it and reports <c>TimedOut</c>. Default: 60 seconds.</summary>
    public TimeSpan WallClock { get; init; } = TimeSpan.FromSeconds(60);

    /// <summary>What is kept of each output stream; the rest is read and discarded. Default: 1 MiB.</summary>
    public long OutputBytes { get; init; } = MiB;

    /// <summary>One file copied in or out. Default: 16 MiB.</summary>
    public long FileBytes { get; init; } = 16 * MiB;

    /// <summary>The files of one execution together. Default: 64 MiB.</summary>
    public long ExecutionFileBytes { get; init; } = 64 * MiB;

    /// <summary>How many files may be copied in, and how many copied out, for one execution. Default: 64.</summary>
    public int ExecutionFiles { get; init; } = 64;

    /// <summary>The limits of a settings section.</summary>
    /// <param name="options">The settings.</param>
    /// <returns>The limits.</returns>
    public static SandboxLimits FromOptions(SandboxLimitsOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return new SandboxLimits
        {
            Processors = options.Processors,
            CpuTime = options.CpuTime,
            MemoryBytes = options.MemoryBytes,
            Processes = options.Processes,
            WorkDiskBytes = options.WorkDiskBytes,
            TempDiskBytes = options.TempDiskBytes,
            WallClock = options.WallClock,
            OutputBytes = options.OutputBytes,
            FileBytes = options.FileBytes,
            ExecutionFileBytes = options.ExecutionFileBytes,
            ExecutionFiles = options.ExecutionFiles,
        };
    }

    /// <summary>These limits narrowed to a ceiling: each is the lower of the two.</summary>
    /// <param name="ceiling">The ceiling.</param>
    /// <returns>The narrowed limits.</returns>
    public SandboxLimits NarrowTo(SandboxLimits ceiling)
    {
        ArgumentNullException.ThrowIfNull(ceiling);
        return new SandboxLimits
        {
            Processors = Math.Min(Processors, ceiling.Processors),
            CpuTime = CpuTime < ceiling.CpuTime ? CpuTime : ceiling.CpuTime,
            MemoryBytes = Math.Min(MemoryBytes, ceiling.MemoryBytes),
            Processes = Math.Min(Processes, ceiling.Processes),
            WorkDiskBytes = Math.Min(WorkDiskBytes, ceiling.WorkDiskBytes),
            TempDiskBytes = Math.Min(TempDiskBytes, ceiling.TempDiskBytes),
            WallClock = WallClock < ceiling.WallClock ? WallClock : ceiling.WallClock,
            OutputBytes = Math.Min(OutputBytes, ceiling.OutputBytes),
            FileBytes = Math.Min(FileBytes, ceiling.FileBytes),
            ExecutionFileBytes = Math.Min(ExecutionFileBytes, ceiling.ExecutionFileBytes),
            ExecutionFiles = Math.Min(ExecutionFiles, ceiling.ExecutionFiles),
        };
    }

    /// <summary>The names of the limits that are above a ceiling.</summary>
    /// <param name="ceiling">The ceiling.</param>
    /// <returns>The names, such as <c>MemoryBytes</c>; none when every limit is within the ceiling.</returns>
    public IReadOnlyList<string> Above(SandboxLimits ceiling)
    {
        ArgumentNullException.ThrowIfNull(ceiling);
        return [.. new (string Name, bool Above)[]
        {
            (nameof(Processors), Processors > ceiling.Processors),
            (nameof(CpuTime), CpuTime > ceiling.CpuTime),
            (nameof(MemoryBytes), MemoryBytes > ceiling.MemoryBytes),
            (nameof(Processes), Processes > ceiling.Processes),
            (nameof(WorkDiskBytes), WorkDiskBytes > ceiling.WorkDiskBytes),
            (nameof(TempDiskBytes), TempDiskBytes > ceiling.TempDiskBytes),
            (nameof(WallClock), WallClock > ceiling.WallClock),
            (nameof(OutputBytes), OutputBytes > ceiling.OutputBytes),
            (nameof(FileBytes), FileBytes > ceiling.FileBytes),
            (nameof(ExecutionFileBytes), ExecutionFileBytes > ceiling.ExecutionFileBytes),
            (nameof(ExecutionFiles), ExecutionFiles > ceiling.ExecutionFiles),
        }.Where(l => l.Above).Select(l => l.Name)];
    }

    /// <summary>The names of the limits that are not positive.</summary>
    /// <returns>The names; none when every limit is positive.</returns>
    public IReadOnlyList<string> NotPositive() =>
    [
        .. new (string Name, bool Bad)[]
        {
            (nameof(Processors), !(Processors > 0)),
            (nameof(CpuTime), CpuTime <= TimeSpan.Zero),
            (nameof(MemoryBytes), MemoryBytes <= 0),
            (nameof(Processes), Processes <= 0),
            (nameof(WorkDiskBytes), WorkDiskBytes <= 0),
            (nameof(TempDiskBytes), TempDiskBytes <= 0),
            (nameof(WallClock), WallClock <= TimeSpan.Zero),
            (nameof(OutputBytes), OutputBytes <= 0),
            (nameof(FileBytes), FileBytes <= 0),
            (nameof(ExecutionFileBytes), ExecutionFileBytes <= 0),
            (nameof(ExecutionFiles), ExecutionFiles <= 0),
        }.Where(l => l.Bad).Select(l => l.Name),
    ];
}
