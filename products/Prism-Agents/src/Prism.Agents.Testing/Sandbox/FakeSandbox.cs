using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Prism.Agents.Sandbox;

namespace Prism.Agents.Testing.Sandbox;

/// <summary>A sandbox of <see cref="FakeSandboxProvider"/>: a work folder in memory and an interpreter of the fake's directives.</summary>
internal sealed class FakeSandbox(string id, SandboxIsolation isolation, SandboxSpec spec, TimeProvider time, Action<FakeSandbox> release) : ISandbox
{
    private readonly ConcurrentDictionary<string, byte[]> _files = new(StringComparer.Ordinal);

    public string Id => id;

    public SandboxIsolation Isolation => isolation;

    public string ImageDigest => "sha256:0000000000000000000000000000000000000000000000000000000000000000";

    public bool IsNew { get; set; } = true;

    public bool Destroyed { get; set; }

    /// <summary>When the sandbox was last given back, on the provider's clock; null while it is in use.</summary>
    public DateTimeOffset? ReleasedAt { get; set; }

    /// <summary>How long the sandbox may go unused before it is destroyed with its files.</summary>
    public TimeSpan IdleLimit => spec.IdleLimit;

    public async ValueTask CopyInAsync(string name, Stream content, long length, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(content);
        if (length > spec.Limits.FileBytes)
        {
            throw new PermanentPortException($"The file '{name}' has {length} bytes, above the limit of {spec.Limits.FileBytes}.");
        }

        using var copy = new MemoryStream();
        await content.CopyToAsync(copy, ct);
        _files[name] = copy.ToArray();
    }

    public async ValueTask<SandboxExecution> ExecuteAsync(SandboxRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(Destroyed, this);
        if (!string.Equals(request.Language, spec.Language, StringComparison.OrdinalIgnoreCase))
        {
            throw new PermanentPortException($"The sandbox runs '{spec.Language}', not '{request.Language}'.");
        }

        var start = time.GetTimestamp();
        var limit = request.TimeLimit is { } asked && asked < spec.Limits.WallClock ? asked : spec.Limits.WallClock;
        var output = new StringBuilder();
        var error = new StringBuilder();
        var exit = 0;
        JsonElement? result = null;
        var timedOut = false;
        var limits = new List<string>();
        foreach (var line in request.Code.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var (verb, rest) = line.IndexOf(' ', StringComparison.Ordinal) is var space and > 0 ? (line[..space], line[(space + 1)..]) : (line, string.Empty);
            switch (verb)
            {
                case "print":
                    output.Append(rest).Append('\n');
                    break;
                case "error":
                    error.Append(rest).Append('\n');
                    break;
                case "exit":
                    exit = int.Parse(rest, CultureInfo.InvariantCulture);
                    break;
                case "input":
                    output.Append(request.Inputs.TryGetValue(rest, out var input) ? input.GetRawText() : "null").Append('\n');
                    break;
                case "return":
                    result = JsonElement.Parse(rest);
                    break;
                case "return-input":
                    result = request.Inputs.TryGetValue(rest, out var value) ? value : null;
                    break;
                case "write":
                    var parts = rest.Split(' ', 2);
                    _files[parts[0]] = Encoding.UTF8.GetBytes(parts.Length > 1 ? parts[1] : string.Empty);
                    break;
                case "read":
                    output.Append(_files.TryGetValue(rest, out var file) ? Encoding.UTF8.GetString(file) : string.Empty).Append('\n');
                    break;
                case "flood":
                    output.Append('x', int.Parse(rest, CultureInfo.InvariantCulture));
                    break;
                case "whoami":
                    // The user of a container sandbox's programs (design 10, section 7).
                    output.Append("65534\n");
                    break;
                case "env":
                    // The fixed, minimal environment of a sandbox (design 10, section 6): nothing of the host's.
                    output.Append("PATH\nHOME\nLANG\n");
                    break;
                case "connect":
                    // No network but loopback, whatever the spec lists: the fake reaches nothing.
                    output.Append("refused\n");
                    break;
                case "fork":
                    if (int.Parse(rest, CultureInfo.InvariantCulture) > spec.Limits.Processes)
                    {
                        limits.Add(nameof(SandboxLimits.Processes));
                        error.Append("fork refused\n");
                        exit = 1;
                    }

                    break;
                case "fill":
                    if (long.Parse(rest, CultureInfo.InvariantCulture) > spec.Limits.WorkDiskBytes)
                    {
                        limits.Add(nameof(SandboxLimits.WorkDiskBytes));
                        error.Append("no space left\n");
                        exit = 1;
                    }

                    break;
                case "alloc":
                    // Killed by the memory limit, as a container's out-of-memory killer does: SIGKILL's exit code (WP-9.5, G-6).
                    if (long.Parse(rest, CultureInfo.InvariantCulture) > spec.Limits.MemoryBytes)
                    {
                        limits.Add(nameof(SandboxLimits.MemoryBytes));
                        error.Append("killed: out of memory\n");
                        exit = 137;
                    }

                    break;
                case "burn":
                    // Stopped by the processor-time limit, which comes before any wall clock: SIGXCPU's exit code, as a container gives.
                    limits.Add(nameof(SandboxLimits.CpuTime));
                    exit = 152;
                    break;
                case "sleep":
                    try
                    {
                        await Task.Delay(limit, time, ct);
                        timedOut = true;
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }

                    break;
                default:
                    error.Append("unknown directive '").Append(verb).Append("'\n");
                    exit = 2;
                    break;
            }

            if (timedOut || exit != 0)
            {
                break;
            }
        }

        var reached = limits;
        var truncated = false;
        string Bound(StringBuilder text)
        {
            if (text.Length <= spec.Limits.OutputBytes)
            {
                return text.ToString();
            }

            truncated = true;
            return text.ToString(0, (int)spec.Limits.OutputBytes);
        }

        var stdout = Bound(output);
        var stderr = Bound(error);
        if (truncated)
        {
            reached.Add(nameof(SandboxLimits.OutputBytes));
        }

        if (timedOut)
        {
            reached.Add(nameof(SandboxLimits.WallClock));
            exit = exit == 0 ? 137 : exit;
        }

        return new SandboxExecution(exit, stdout, stderr, result, time.GetElapsedTime(start), timedOut, truncated) { LimitsReached = reached };
    }

    public ValueTask<IReadOnlyList<SandboxFileInfo>> ListOutputAsync(CancellationToken ct) =>
        ValueTask.FromResult<IReadOnlyList<SandboxFileInfo>>([.. _files.OrderBy(f => f.Key, StringComparer.Ordinal).Select(f => new SandboxFileInfo(f.Key, f.Value.Length))]);

    public ValueTask<Stream> CopyOutAsync(string name, CancellationToken ct) =>
        _files.TryGetValue(name, out var content)
            ? content.Length > spec.Limits.FileBytes
                ? throw new PermanentPortException($"The file '{name}' has {content.Length} bytes, above the limit of {spec.Limits.FileBytes}.")
                : ValueTask.FromResult<Stream>(new MemoryStream(content, writable: false))
            : throw new PermanentPortException($"The sandbox has no file '{name}'.");

    public ValueTask DisposeAsync()
    {
        release(this);
        return ValueTask.CompletedTask;
    }
}
