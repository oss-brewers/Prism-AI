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

        var reached = new List<string>();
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
