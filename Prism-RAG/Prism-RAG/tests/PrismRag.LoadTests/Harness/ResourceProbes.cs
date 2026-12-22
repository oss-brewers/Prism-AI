using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace PrismRag.LoadTests.Harness;

/// <summary>A host's memory and handles at one moment.</summary>
/// <param name="Host">The host sampled.</param>
/// <param name="At">How far into the run.</param>
/// <param name="MemoryBytes">Its memory: the process's working set, or the container's use.</param>
/// <param name="HeapBytes">The managed heap after a full collection, when the probe could settle it first.</param>
/// <param name="Handles">Its handles or open file descriptors, when they can be read.</param>
/// <param name="LimitBytes">The memory it may use, when known.</param>
public sealed record ResourceSample(string Host, TimeSpan At, double MemoryBytes, double? HeapBytes, double? Handles, double? LimitBytes)
{
    /// <summary>What a leak grows: the settled heap where there is one, the memory otherwise.</summary>
    public double Retained => HeapBytes ?? MemoryBytes;
}

/// <summary>Reads a host's memory and handles, for the soak's trend checks and the burst's memory gate.</summary>
public interface IResourceProbe
{
    /// <summary>The host it reads.</summary>
    string Host { get; }

    /// <summary>A sample of the host now; with <paramref name="settle"/>, after a full collection where the probe can force one.</summary>
    Task<ResourceSample> SampleAsync(TimeSpan at, bool settle, CancellationToken cancellationToken);
}

/// <summary>
/// This process, which holds the API hosts of a run on this machine: its working set, the managed heap after a full
/// collection when asked to settle (what a leak in managed code grows), and the handle count. The driver's own state is
/// bounded (histograms of fixed size), so a rise is the hosts'.
/// </summary>
public sealed class ThisProcessProbe : IResourceProbe
{
    /// <inheritdoc />
    public string Host => "test-process";

    /// <inheritdoc />
    public Task<ResourceSample> SampleAsync(TimeSpan at, bool settle, CancellationToken cancellationToken)
    {
        double? heap = null;
        if (settle)
        {
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
            heap = GC.GetTotalMemory(forceFullCollection: false);
        }

        using var process = Process.GetCurrentProcess();
        var limit = GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        return Task.FromResult(new ResourceSample(Host, at, process.WorkingSet64, heap, process.HandleCount, limit));
    }
}

/// <summary>
/// A container of a deployment: its memory and limit from <c>docker stats</c>, and on Linux the open file descriptors of
/// its main process, when this user may read them.
/// </summary>
/// <param name="container">The container's name or id.</param>
public sealed class ContainerProbe(string container) : IResourceProbe
{
    /// <inheritdoc />
    public string Host => container;

    /// <inheritdoc />
    public async Task<ResourceSample> SampleAsync(TimeSpan at, bool settle, CancellationToken cancellationToken)
    {
        var stats = await DockerCli.RunAsync(["stats", "--no-stream", "--format", "{{json .}}", container], cancellationToken).ConfigureAwait(false);
        using var json = JsonDocument.Parse(stats.Output.Trim());
        var usage = json.RootElement.GetProperty("MemUsage").GetString() ?? string.Empty;
        var parts = usage.Split('/', StringSplitOptions.TrimEntries);
        double? handles = null;
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux))
        {
            var pid = (await DockerCli.RunAsync(["inspect", "-f", "{{.State.Pid}}", container], cancellationToken).ConfigureAwait(false)).Output.Trim();
            try
            {
                handles = Directory.GetFileSystemEntries($"/proc/{pid}/fd").Length;
            }
            catch (UnauthorizedAccessException)
            {
                // The container's process belongs to another user; its descriptors are not checked.
            }
        }

        return new ResourceSample(Host, at, Bytes(parts[0]), null, handles, parts.Length > 1 ? Bytes(parts[1]) : null);
    }

    /// <summary>A size as <c>docker stats</c> prints it, such as <c>512.3MiB</c>.</summary>
    public static double Bytes(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var units = new (string Suffix, double Factor)[] { ("KiB", 1024), ("MiB", 1024 * 1024), ("GiB", 1024d * 1024 * 1024), ("kB", 1000), ("MB", 1e6), ("GB", 1e9), ("B", 1) };
        foreach (var (suffix, factor) in units)
        {
            if (text.EndsWith(suffix, StringComparison.Ordinal))
            {
                return double.Parse(text[..^suffix.Length], CultureInfo.InvariantCulture) * factor;
            }
        }

        return double.Parse(text, CultureInfo.InvariantCulture);
    }
}

/// <summary>What a <c>docker</c> command printed, and how it ended.</summary>
/// <param name="ExitCode">Its exit code.</param>
/// <param name="Output">What it wrote, both streams.</param>
public sealed record DockerResult(int ExitCode, string Output);

/// <summary>Runs the <c>docker</c> command line.</summary>
public static class DockerCli
{
    /// <summary>Runs <c>docker</c> with the arguments and waits for it.</summary>
    public static async Task<DockerResult> RunAsync(IEnumerable<string> arguments, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var start = new ProcessStartInfo("docker") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException("docker did not start.");
        var output = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        return new DockerResult(process.ExitCode, await output.ConfigureAwait(false) + await error.ConfigureAwait(false));
    }
}
