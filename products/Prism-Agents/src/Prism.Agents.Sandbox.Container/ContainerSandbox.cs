using System.Formats.Tar;
using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Docker.DotNet;
using Docker.DotNet.Models;

namespace Prism.Agents.Sandbox.Container;

/// <summary>One container sandbox (design 10, sections 1, 3, 4, 6 and 7): its container and volume, and with a network list its internal network
/// and proxy, for one tenant and one session. The provider keeps it for the session between acquisitions, each a lease
/// (<see cref="ContainerSandboxLease"/>), until the session ends, it stays unused past its idle limit, or it nears the expiry by which any host's
/// sweep removes it; then it is removed with its files. Programs run one at a time, by <c>exec</c> of the language's client as the unprivileged
/// user in the work folder, in the session's interpreter, so that what one program defines the next can use. At the wall-clock limit, when the
/// caller cancels, or when the program reached the process limit, the container is restarted, which stops every process of the program and
/// keeps the files of the work folder, and the interpreter's state is lost (<see cref="SandboxExecution.SessionReset"/>). After each execution
/// the container's own counters say which other limits were reached. Files are copied in and out of the work folder as archives, with the file
/// limits of one execution and the path checks of <see cref="SandboxPath"/>; a link or a folder is never copied out.</summary>
internal sealed class ContainerSandbox : ISandbox
{
    private const UnixFileMode ReadOnlyFile = UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const UnixFileMode ProgramFile = ReadOnlyFile | UnixFileMode.UserWrite;
    private const int StatusBytes = 4096;
    private readonly ContainerSandboxProvider _provider;
    private readonly ContainerLanguage _language;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _lock = new();
    private TimeSpan _idleLimit;
    private int _leases;
    private bool _leased;
    private bool _ending;
    private DateTimeOffset _lastUsed;
    private int _disposed;
    private int _diskFull;
    private Usage _baseline = new(0, 0, 0, -1);
    private bool _state;
    private bool _resetPending;
    private long _inBytes;
    private int _inFiles;
    private long _outBytes;
    private int _outFiles;

    public ContainerSandbox(ContainerSandboxProvider provider, string id, string volume, SandboxSpec spec, ContainerLanguage language, string image,
        SandboxIsolation isolation, DateTimeOffset expires, SandboxEgress? egress)
    {
        _provider = provider;
        _language = language;
        Id = id;
        Volume = volume;
        Spec = spec;
        Isolation = isolation;
        Expires = expires;
        Egress = egress;
        ImageDigest = image[(image.IndexOf('@', StringComparison.Ordinal) + 1)..];
        _idleLimit = spec.IdleLimit;
        _lastUsed = provider.Time.GetUtcNow();
    }

    /// <inheritdoc />
    public string Id { get; }

    /// <inheritdoc />
    public SandboxIsolation Isolation { get; }

    /// <inheritdoc />
    public string ImageDigest { get; }

    /// <inheritdoc />
    public bool IsNew => true;

    /// <summary>The spec the sandbox was made for.</summary>
    public SandboxSpec Spec { get; }

    /// <summary>The name of the sandbox's volume.</summary>
    public string Volume { get; }

    /// <summary>The internal network and proxy of a sandbox with a network list; null without one.</summary>
    public SandboxEgress? Egress { get; }

    /// <summary>The expiry its container is labelled with, by which any host's sweep removes it.</summary>
    public DateTimeOffset Expires { get; }

    /// <summary>Whether the sandbox has been removed.</summary>
    public bool Disposed => Volatile.Read(ref _disposed) == 1;

    /// <summary>The language the sandbox runs, which names its image.</summary>
    public string Language => _language.Name;

    /// <summary>Whether the disk watch found the work folder at its size (<see cref="WatchDiskAsync"/>): the sandbox runs nothing more.</summary>
    public bool DiskFull => Volatile.Read(ref _diskFull) == 1;

    /// <summary>When a lease of the sandbox was last taken or given back.</summary>
    public DateTimeOffset LastUsed
    {
        get
        {
            lock (_lock)
            {
                return _lastUsed;
            }
        }
    }

    private DockerClient Client => _provider.Client;

    /// <summary>Takes a lease of the sandbox for a spec: refused when the sandbox is ending or removed, idle past its limit, too near its
    /// expiry for an execution to finish, or made for other limits, another network or a lower level than the spec asks for.</summary>
    /// <param name="spec">The spec of the acquisition.</param>
    /// <param name="now">The time.</param>
    /// <param name="isNew">Whether this is the sandbox's first lease.</param>
    /// <returns>Whether the lease was taken.</returns>
    public bool TryLease(SandboxSpec spec, DateTimeOffset now, out bool isNew)
    {
        lock (_lock)
        {
            isNew = !_leased;
            if (_ending || Disposed || DiskFull || !Equals(spec.Limits, Spec.Limits) || !Equals(spec.Network, Spec.Network) || !Isolation.Satisfies(spec.MinimumIsolation)
                || (_leases == 0 && _leased && now - _lastUsed >= _idleLimit) || now + spec.Limits.WallClock + ContainerSandboxProvider.ExpiryMargin >= Expires)
            {
                return false;
            }

            _idleLimit = spec.IdleLimit;
            _leases++;
            _leased = true;
            _lastUsed = now;
            return true;
        }
    }

    /// <summary>Takes the first lease of a sandbox just made, whatever its expiry: a sandbox is made for the acquisition that asked for it.</summary>
    /// <param name="now">The time.</param>
    public void LeaseFirst(DateTimeOffset now)
    {
        lock (_lock)
        {
            _leases++;
            _leased = true;
            _lastUsed = now;
        }
    }

    /// <summary>Gives a lease back.</summary>
    /// <param name="now">The time.</param>
    /// <returns>Whether the sandbox is to be removed now: it was ending, and this was its last lease.</returns>
    public bool Release(DateTimeOffset now)
    {
        lock (_lock)
        {
            _leases = Math.Max(0, _leases - 1);
            _lastUsed = now;
            return _ending && _leases == 0;
        }
    }

    /// <summary>Marks the sandbox as ending: no lease is taken from now on.</summary>
    /// <returns>Whether it is to be removed now, since no lease holds it.</returns>
    public bool End()
    {
        lock (_lock)
        {
            _ending = true;
            return _leases == 0;
        }
    }

    /// <summary>Marks a kept sandbox that no lease holds as ending, so that it can give way to another (WP-9.4, R-13): false when a lease holds it
    /// or it is already ending.</summary>
    /// <returns>Whether it was marked, and is to be removed now.</returns>
    public bool TryEvict()
    {
        lock (_lock)
        {
            if (_ending || _leases > 0)
            {
                return false;
            }

            _ending = true;
            return true;
        }
    }

    /// <summary>The disk watch (design 10, section 4; WP-9.4, R-12): measures the work folder, also between executions and while one runs, and
    /// when it holds <see cref="SandboxLimits.WorkDiskBytes"/> or more, as a process that outlived its execution, or the session's interpreter, can
    /// make it, restarts the container, which stops every process in it and keeps the files, so that nothing writes more. The provider then ends
    /// the session, and its sandbox is removed with its files at once or when its lease is given back; an execution under way ends with
    /// <c>WorkDiskBytes</c> among its limits reached, and none runs after it.</summary>
    /// <param name="ct">Cancels the measure.</param>
    /// <returns>Whether the work folder was found at its size, and the session is to end.</returns>
    public async Task<bool> WatchDiskAsync(CancellationToken ct)
    {
        lock (_lock)
        {
            if (_ending || Disposed || DiskFull)
            {
                return false;
            }
        }

        var usage = await UsageAsync(ct).ConfigureAwait(false);
        if (usage is null || usage.Work < Spec.Limits.WorkDiskBytes || Interlocked.Exchange(ref _diskFull, 1) == 1)
        {
            return false;
        }

        try
        {
            await Client.Containers.RestartContainerAsync(Id, new ContainerRestartParameters { WaitBeforeKillSeconds = 0 }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception failure) when (ContainerSandboxProvider.IsEngineFailure(failure))
        {
            // The container is removed with the session all the same, at once or when its lease is given back.
        }

        return true;
    }

    /// <summary>Whether the reaper is to remove the sandbox: unused, and idle past its limit or near its expiry.</summary>
    /// <param name="now">The time.</param>
    /// <returns>Whether to remove it.</returns>
    public bool Reapable(DateTimeOffset now)
    {
        lock (_lock)
        {
            return _leases == 0 && (_ending || now - _lastUsed >= _idleLimit || now + ContainerSandboxProvider.ExpiryMargin >= Expires);
        }
    }

    /// <inheritdoc />
    public async ValueTask<SandboxExecution> ExecuteAsync(SandboxRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(Disposed, this);
        if (!string.Equals(request.Language, _language.Name, StringComparison.OrdinalIgnoreCase))
        {
            throw new PermanentPortException($"The sandbox runs {_language.Name}, not '{request.Language}'.");
        }

        var limit = request.TimeLimit is { } asked && asked > TimeSpan.Zero && asked < Spec.Limits.WallClock ? asked : Spec.Limits.WallClock;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (DiskFull)
            {
                throw DiskFullRefusal();
            }

            (_outBytes, _outFiles) = (0, 0);
            var execution = await RunAsync(request, limit, ct).ConfigureAwait(false);
            (_inBytes, _inFiles) = (0, 0);
            return execution;
        }
        catch (Exception failure) when (ContainerSandboxProvider.IsEngineFailure(failure))
        {
            throw ContainerSandboxProvider.Unavailable("failed while running the program", failure);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask CopyInAsync(string name, Stream content, long length, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(content);
        ObjectDisposedException.ThrowIf(Disposed, this);
        var path = SandboxPath.Check(name);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        var limits = Spec.Limits;
        if (length > limits.FileBytes)
        {
            throw new PermanentPortException($"The file '{path}' is {length} bytes, above the sandbox's limit of {limits.FileBytes} bytes a file ({nameof(SandboxLimits.FileBytes)}).");
        }

        using var data = new MemoryStream((int)length);
        var buffer = new byte[81920];
        while (data.Length <= length)
        {
            var count = await content.ReadAsync(buffer.AsMemory(0, (int)Math.Min(buffer.Length, length + 1 - data.Length)), ct).ConfigureAwait(false);
            if (count == 0)
            {
                break;
            }

            data.Write(buffer, 0, count);
        }

        if (data.Length != length)
        {
            throw new PermanentPortException($"The file '{path}' is not {length} bytes long, as its copy said.");
        }

        data.Position = 0;
        using var archive = new MemoryStream();
        using (var writer = new TarWriter(archive, TarEntryFormat.Pax, leaveOpen: true))
        {
            foreach (var folder in SandboxPath.Parents(path))
            {
                ContainerSandboxProvider.Folder(writer, folder, ContainerHardening.Nobody, ContainerSandboxProvider.ReadOnlyFolder | UnixFileMode.UserWrite);
            }

            writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, path) { Uid = ContainerHardening.Nobody, Gid = ContainerHardening.Nobody, Mode = ProgramFile, DataStream = data });
        }

        archive.Position = 0;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CheckExecutionFiles(path, _inFiles, _inBytes, length, "in");
            await CheckNoLinkAsync(path, ct).ConfigureAwait(false);
            await _provider.ExtractAsync(Id, ContainerLanguage.WorkFolder, archive, ct).ConfigureAwait(false);
            (_inFiles, _inBytes) = (_inFiles + 1, _inBytes + length);
        }
        catch (Exception failure) when (ContainerSandboxProvider.IsEngineFailure(failure))
        {
            throw ContainerSandboxProvider.Unavailable($"could not copy the file '{path}' in", failure);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<SandboxFileInfo>> ListOutputAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        try
        {
            var files = new List<SandboxFileInfo>();
            await foreach (var entry in EntriesAsync(ContainerLanguage.WorkFolder, copyData: false, ct).ConfigureAwait(false))
            {
                // The archive of the work folder names its entries work/…, the folder's own name first.
                if (entry.EntryType is TarEntryType.RegularFile or TarEntryType.V7RegularFile && entry.Name.IndexOf('/', StringComparison.Ordinal) is var slash and > 0)
                {
                    files.Add(new SandboxFileInfo(entry.Name[(slash + 1)..], entry.Length));
                }
            }

            return files;
        }
        catch (Exception failure) when (ContainerSandboxProvider.IsEngineFailure(failure))
        {
            throw ContainerSandboxProvider.Unavailable("could not list its files", failure);
        }
    }

    /// <inheritdoc />
    public async ValueTask<Stream> CopyOutAsync(string name, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Disposed, this);
        var path = SandboxPath.Check(name);
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            CheckExecutionFiles(path, _outFiles, _outBytes, 0, "out");
            TarEntry? entry;
            try
            {
                await CheckNoLinkAsync(path, ct).ConfigureAwait(false);
                entry = await SingleEntryAsync($"{ContainerLanguage.WorkFolder}/{path}", path, ct).ConfigureAwait(false);
            }
            catch (Exception failure) when (ContainerSandboxProvider.IsEngineFailure(failure))
            {
                throw ContainerSandboxProvider.Unavailable($"could not copy the file '{path}' out", failure);
            }

            if (entry is null)
            {
                throw new PermanentPortException($"The work folder has no file '{path}'.");
            }

            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.DataStream is null)
            {
                throw new PermanentPortException($"'{path}' is not a regular file of the work folder: a link or a folder is not copied out.");
            }

            CheckExecutionFiles(path, _outFiles, _outBytes, entry.Length, "out");
            var copy = new MemoryStream((int)entry.Length);
            await entry.DataStream.CopyToAsync(copy, ct).ConfigureAwait(false);
            copy.Position = 0;
            (_outFiles, _outBytes) = (_outFiles + 1, _outBytes + entry.Length);
            return copy;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Removes the container, its volume, and its network and proxy.</summary>
    /// <returns>A task that completes when they are removed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        // The gate is not disposed of: an execution still running when the provider is disposed of releases it afterwards.
        _provider.Forget(this);
        await _provider.RemoveAsync(Id, Volume).ConfigureAwait(false);
        if (Egress is { } egress)
        {
            await _provider.RemoveEgressAsync(egress).ConfigureAwait(false);
        }
    }

    // A folder of a path in the work folder that is a link: the engine would follow it, out of the work folder, so the copy is refused. The
    // last segment needs no check: a link there is copied out as a link, which is refused, and copying in replaces it.
    private async Task CheckNoLinkAsync(string path, CancellationToken ct)
    {
        foreach (var folder in SandboxPath.Parents(path))
        {
            ContainerArchiveResponse stat;
            try
            {
                stat = await Client.Containers.GetArchiveFromContainerAsync(Id, new ContainerPathStatParameters { Path = $"{ContainerLanguage.WorkFolder}/{folder.TrimEnd('/')}" }, true, ct)
                    .ConfigureAwait(false);
            }
            catch (DockerApiException failure) when (failure.StatusCode == HttpStatusCode.NotFound)
            {
                return;
            }

            stat.Stream?.Dispose();
            if (stat.Stat is { } found && (!string.IsNullOrEmpty(found.LinkTarget) || (found.Mode & (1u << 27)) != 0))
            {
                throw new PermanentPortException($"'{folder.TrimEnd('/')}' of '{path}' is a link: a path through a link is neither copied in nor out.");
            }
        }
    }

    // The limits of the files of one execution: the count and the bytes copied in before it, or out after it.
    private void CheckExecutionFiles(string path, int files, long bytes, long length, string direction)
    {
        var limits = Spec.Limits;
        if (files + 1 > limits.ExecutionFiles)
        {
            throw new PermanentPortException($"The file '{path}' would be file {files + 1} copied {direction} for one execution, above the sandbox's limit of "
                + $"{limits.ExecutionFiles} ({nameof(SandboxLimits.ExecutionFiles)}).");
        }

        if (bytes + length > limits.ExecutionFileBytes)
        {
            throw new PermanentPortException($"The file '{path}' would bring the files copied {direction} for one execution to {bytes + length} bytes, above the sandbox's "
                + $"limit of {limits.ExecutionFileBytes} ({nameof(SandboxLimits.ExecutionFileBytes)}).");
        }
    }

    private async Task<SandboxExecution> RunAsync(SandboxRequest request, TimeSpan limit, CancellationToken ct)
    {
        using (var program = Program(request))
        {
            await _provider.ExtractAsync(Id, ContainerLanguage.Root, program, ct).ConfigureAwait(false);
        }

        var exec = await Client.Exec.CreateContainerExecAsync(Id, new ContainerExecCreateParameters
        {
            Cmd = [.. _language.Run],
            User = $"{ContainerHardening.Nobody}:{ContainerHardening.Nobody}",
            WorkingDir = ContainerLanguage.WorkFolder,
            AttachStdout = true,
            AttachStderr = true,
        }, ct).ConfigureAwait(false);

        var time = _provider.Time;
        var started = time.GetTimestamp();
        MultiplexedStream stream;
        try
        {
            stream = await Client.Exec.StartContainerExecAsync(exec.ID, new ContainerExecStartParameters(), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The engine may have started the program before the cancellation reached it: stop it.
            await RestartAsync(reported: false).ConfigureAwait(false);
            throw;
        }

        using var reading = new CancellationTokenSource();
        var output = ContainerOutput.ReadAsync(stream, Spec.Limits.OutputBytes, reading.Token);
        bool timedOut;
        var restarted = false;
        try
        {
            using var waiting = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var deadline = Task.Delay(limit, time, waiting.Token);
            var first = await Task.WhenAny(output, deadline).ConfigureAwait(false);
            await waiting.CancelAsync().ConfigureAwait(false);
            timedOut = first != output && !output.IsCompleted && !ct.IsCancellationRequested;
            if (first != output && !output.IsCompleted)
            {
                // Restarting the container stops every process of the program, whatever it forked, and keeps the work folder.
                await RestartAsync(reported: timedOut).ConfigureAwait(false);
                restarted = true;
            }
        }
        finally
        {
            if (!output.IsCompleted)
            {
                reading.CancelAfter(TimeSpan.FromSeconds(5));
            }

            await output.ConfigureAwait(false);
            stream.Dispose();
        }

        ct.ThrowIfCancellationRequested();
        var streams = await output.ConfigureAwait(false);
        var reached = new List<string>();
        if (timedOut)
        {
            reached.Add(nameof(SandboxLimits.WallClock));
        }

        if (streams.Truncated)
        {
            reached.Add(nameof(SandboxLimits.OutputBytes));
        }

        if (timedOut || restarted)
        {
            return new SandboxExecution(137, streams.Output, streams.Error, null, time.GetElapsedTime(started), timedOut, streams.Truncated)
            {
                LimitsReached = reached,
                SessionReset = true,
            };
        }

        var exitCode = (int)await _provider.ExitCodeAsync(exec.ID, ct).ConfigureAwait(false);
        var duration = time.GetElapsedTime(started);
        var (result, status) = await ResultAsync(ct).ConfigureAwait(false);
        var reset = _resetPending || status.Reset || status.Ended;
        var usage = await UsageAsync(ct).ConfigureAwait(false);
        if (usage is null)
        {
            // No process can be started in the sandbox, so what the program left holds every process the limit allows: stopping them is the
            // only way to run anything in it again.
            reached.Add(nameof(SandboxLimits.Processes));
            await RestartAsync(reported: true).ConfigureAwait(false);
            reset = true;
        }
        else
        {
            Reached(reached, usage, exitCode);
            if (usage.Pids > _baseline.Pids)
            {
                // The program reached the process limit: what it forked is stopped with it, as at the wall-clock limit (SBX-6).
                await RestartAsync(reported: true).ConfigureAwait(false);
                reset = true;
            }
            else
            {
                _baseline = usage;
                _state = !status.Ended;
            }
        }

        _resetPending = false;
        if (DiskFull)
        {
            // The disk watch stopped the program, and the session ends: what it defined is gone with the sandbox.
            reset = true;
            if (!reached.Contains(nameof(SandboxLimits.WorkDiskBytes)))
            {
                reached.Add(nameof(SandboxLimits.WorkDiskBytes));
            }
        }

        return new SandboxExecution(exitCode, streams.Output, streams.Error, result, duration, false, streams.Truncated) { LimitsReached = reached, SessionReset = reset };
    }

    private PermanentPortException DiskFullRefusal() =>
        new($"The work folder of the sandbox reached its size of {Spec.Limits.WorkDiskBytes} bytes ({nameof(SandboxLimits.WorkDiskBytes)}) and its session was ended with "
            + "its files; nothing ran. Acquire the session again for a new sandbox.");

    // The limits an execution reached, from the container's counters since the last execution and the program's exit code: an out-of-memory
    // kill, a refused fork, a processor-time signal (152) or a file-size signal (153), a work folder at its size, a temporary folder full.
    private void Reached(List<string> reached, Usage usage, int exitCode)
    {
        var limits = Spec.Limits;
        if (usage.Oom > _baseline.Oom)
        {
            reached.Add(nameof(SandboxLimits.MemoryBytes));
        }

        if (exitCode == 152)
        {
            reached.Add(nameof(SandboxLimits.CpuTime));
        }

        if (usage.Pids > _baseline.Pids)
        {
            reached.Add(nameof(SandboxLimits.Processes));
        }

        if (exitCode == 153 || usage.Work >= limits.WorkDiskBytes)
        {
            reached.Add(nameof(SandboxLimits.WorkDiskBytes));
        }

        if (usage.TempFree is >= 0 and < 4096)
        {
            reached.Add(nameof(SandboxLimits.TempDiskBytes));
        }
    }

    // Restarts the container, which stops every process in it, the session's interpreter among them, and keeps the work folder. The loss of the
    // interpreter's state is reported by the execution that restarted it, or else by the next.
    private async Task RestartAsync(bool reported)
    {
        await Client.Containers.RestartContainerAsync(Id, new ContainerRestartParameters { WaitBeforeKillSeconds = 0 }, CancellationToken.None).ConfigureAwait(false);
        _resetPending = !reported && (_state || _resetPending);
        _state = false;
        _baseline = await UsageAsync(CancellationToken.None).ConfigureAwait(false) ?? new Usage(0, 0, 0, -1);
    }

    // What the sandbox's processes used, read by the language's interpreter as the container's own user, which no program can trace; null when
    // no process can be started in the sandbox.
    private async Task<Usage?> UsageAsync(CancellationToken ct)
    {
        try
        {
            var (exit, output) = await _provider.RunAsync(Id, _language.Usage, ct, ContainerHardening.Keeper, "/").ConfigureAwait(false);
            if (exit != 0)
            {
                return null;
            }

            using var document = JsonDocument.Parse(output);
            var root = document.RootElement;
            return new Usage(root.GetProperty("oom").GetInt64(), root.GetProperty("pids").GetInt64(), root.GetProperty("work").GetInt64(), root.GetProperty("tempFree").GetInt64());
        }
        catch (Exception failure) when (failure is JsonException or KeyNotFoundException or InvalidOperationException or DockerApiException)
        {
            return null;
        }
    }

    // The client, the interpreter, the program and its inputs, owned by root and read-only to the program.
    private MemoryStream Program(SandboxRequest request)
    {
        var inputs = new JsonObject();
        foreach (var (name, value) in request.Inputs)
        {
            inputs[name] = JsonNode.Parse(value.GetRawText());
        }

        var archive = new MemoryStream();
        using (var writer = new TarWriter(archive, TarEntryFormat.Pax, leaveOpen: true))
        {
            File(writer, "run/" + _language.ClientFile, _language.ClientSource);
            File(writer, "run/" + _language.KernelFile, _language.KernelSource);
            File(writer, "run/" + _language.CodeFile, request.Code);
            File(writer, "run/inputs.json", inputs.ToJsonString());
        }

        archive.Position = 0;
        return archive;
    }

    private static void File(TarWriter writer, string name, string text) =>
        writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { Uid = 0, Gid = 0, Mode = ReadOnlyFile, DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });

    // What main returned and what the client said, from the archive of the result folder, read into memory first within the file limit (the
    // engine's stream fails when an entry is read from it directly): the result is null when main returned nothing, or what it wrote is not
    // JSON or is above the file limit; the status says whether the interpreter was found gone, or ended.
    private async Task<(JsonElement? Result, Status Status)> ResultAsync(CancellationToken ct)
    {
        JsonElement? result = null;
        var status = new Status(false, false);
        using var archive = await BoundedAsync(ContainerLanguage.ResultFolder, Spec.Limits.FileBytes + StatusBytes + 64 * 1024, ct).ConfigureAwait(false);
        if (archive is null)
        {
            return (result, status);
        }

        var reader = new TarReader(archive);
        await using (reader.ConfigureAwait(false))
        {
            while (await reader.GetNextEntryAsync(copyData: false, ct).ConfigureAwait(false) is { } entry)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.DataStream is null)
                {
                    continue;
                }

                if (entry.Name == ContainerLanguage.ResultEntry && entry.Length <= Spec.Limits.FileBytes)
                {
                    result = Json(await ReadAsync(entry.DataStream, ct).ConfigureAwait(false));
                }
                else if (entry.Name == ContainerLanguage.StatusEntry && entry.Length <= StatusBytes
                    && Json(await ReadAsync(entry.DataStream, ct).ConfigureAwait(false)) is { ValueKind: JsonValueKind.Object } read)
                {
                    status = new Status(Flag(read, "reset"), Flag(read, "ended"));
                }
            }
        }

        return (result, status);
    }

    // The archive of a path in the sandbox, read into memory; null when the path does not exist or the archive is larger than the room given,
    // as when a program left a large file in the result folder.
    private async Task<MemoryStream?> BoundedAsync(string path, long room, CancellationToken ct)
    {
        ContainerArchiveResponse response;
        try
        {
            response = await Client.Containers.GetArchiveFromContainerAsync(Id, new ContainerPathStatParameters { Path = path }, false, ct).ConfigureAwait(false);
        }
        catch (DockerApiException failure) when (failure.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (response.Stream is not { } archive)
        {
            return null;
        }

        var bounded = new MemoryStream();
        await using (archive.ConfigureAwait(false))
        {
            var buffer = new byte[81920];
            int count;
            while ((count = await archive.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                if (bounded.Length + count > room)
                {
                    await bounded.DisposeAsync().ConfigureAwait(false);
                    return null;
                }

                bounded.Write(buffer, 0, count);
            }
        }

        bounded.Position = 0;
        return bounded;
    }

    private static async Task<string> ReadAsync(Stream data, CancellationToken ct)
    {
        using var reader = new StreamReader(data, Encoding.UTF8, leaveOpen: true);
        return await reader.ReadToEndAsync(ct).ConfigureAwait(false);
    }

    private static JsonElement? Json(string text)
    {
        try
        {
            return JsonElement.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool Flag(JsonElement status, string name) => status.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.True;

    // The one entry of the archive of a file, read into memory within the file limit; null when the path does not exist. A file above the limit
    // is refused before it is read whole.
    private async Task<TarEntry?> SingleEntryAsync(string path, string shown, CancellationToken ct)
    {
        ContainerArchiveResponse response;
        try
        {
            response = await Client.Containers.GetArchiveFromContainerAsync(Id, new ContainerPathStatParameters { Path = path }, false, ct).ConfigureAwait(false);
        }
        catch (DockerApiException failure) when (failure.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (response.Stat is { } stat && stat.Size > Spec.Limits.FileBytes)
        {
            response.Stream?.Dispose();
            throw TooLarge(shown, stat.Size);
        }

        if (response.Stream is not { } archive)
        {
            return null;
        }

        var bounded = new MemoryStream();
        await using (archive.ConfigureAwait(false))
        {
            var buffer = new byte[81920];
            var room = Spec.Limits.FileBytes + 64 * 1024;
            int count;
            while ((count = await archive.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
            {
                if (bounded.Length + count > room)
                {
                    throw TooLarge(shown, bounded.Length + count);
                }

                bounded.Write(buffer, 0, count);
            }
        }

        bounded.Position = 0;
        var reader = new TarReader(bounded);
        var entry = await reader.GetNextEntryAsync(copyData: false, ct).ConfigureAwait(false);
        if (entry is not null && entry.Length > Spec.Limits.FileBytes)
        {
            throw TooLarge(shown, entry.Length);
        }

        return entry;
    }

    private PermanentPortException TooLarge(string shown, long length) =>
        new(string.Create(CultureInfo.InvariantCulture, $"The file '{shown}' is {length} bytes or more, above the sandbox's limit of {Spec.Limits.FileBytes} bytes a file ({nameof(SandboxLimits.FileBytes)})."));

    // The entries of the archive of a path in the sandbox; none when the path does not exist.
    private async IAsyncEnumerable<TarEntry> EntriesAsync(string path, bool copyData, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        ContainerArchiveResponse response;
        try
        {
            response = await Client.Containers.GetArchiveFromContainerAsync(Id, new ContainerPathStatParameters { Path = path }, false, ct).ConfigureAwait(false);
        }
        catch (DockerApiException failure) when (failure.StatusCode == HttpStatusCode.NotFound)
        {
            yield break;
        }

        if (response.Stream is not { } archive)
        {
            yield break;
        }

        await using (archive.ConfigureAwait(false))
        {
            var reader = new TarReader(archive);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.GetNextEntryAsync(copyData, ct).ConfigureAwait(false) is { } entry)
                {
                    yield return entry;
                }
            }
        }
    }

    // The container's counters and the sizes the usage command read: out-of-memory kills, refused forks, the work folder's bytes, the
    // temporary folder's free bytes (-1 when unknown).
    private sealed record Usage(long Oom, long Pids, long Work, long TempFree);

    private sealed record Status(bool Reset, bool Ended);
}
