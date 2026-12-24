using System.Formats.Tar;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Docker.DotNet;
using Docker.DotNet.Models;

namespace Prism.Agents.Sandbox.Container;

/// <summary>One container sandbox (design 10, sections 1, 4, 6 and 7): its container and volume, for one tenant and one session, removed when it
/// is disposed of. Programs run one at a time, by <c>exec</c> as the unprivileged user in the work folder; at the wall-clock limit, or when the
/// caller cancels, the container is restarted, which stops every process of the program and keeps the files of the work folder. Files are
/// copied in and out of the work folder as archives, with the file limit and the path checks of <see cref="SandboxPath"/>; a link or a folder is
/// never copied out.</summary>
internal sealed class ContainerSandbox : ISandbox
{
    private const UnixFileMode ReadOnlyFile = UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
    private const UnixFileMode ProgramFile = ReadOnlyFile | UnixFileMode.UserWrite;
    private readonly ContainerSandboxProvider _provider;
    private readonly string _volume;
    private readonly SandboxSpec _spec;
    private readonly ContainerLanguage _language;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _disposed;

    public ContainerSandbox(ContainerSandboxProvider provider, string id, string volume, SandboxSpec spec, ContainerLanguage language, string image, SandboxIsolation isolation)
    {
        _provider = provider;
        _volume = volume;
        _spec = spec;
        _language = language;
        Id = id;
        Isolation = isolation;
        ImageDigest = image[(image.IndexOf('@', StringComparison.Ordinal) + 1)..];
    }

    /// <inheritdoc />
    public string Id { get; }

    /// <inheritdoc />
    public SandboxIsolation Isolation { get; }

    /// <inheritdoc />
    public string ImageDigest { get; }

    /// <inheritdoc />
    public bool IsNew => true;

    /// <summary>The spec the sandbox was acquired with.</summary>
    public SandboxSpec Spec => _spec;

    /// <summary>The name of the sandbox's volume.</summary>
    public string Volume => _volume;

    private DockerClient Client => _provider.Client;

    /// <inheritdoc />
    public async ValueTask<SandboxExecution> ExecuteAsync(SandboxRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        if (!string.Equals(request.Language, _language.Name, StringComparison.OrdinalIgnoreCase))
        {
            throw new PermanentPortException($"The sandbox runs {_language.Name}, not '{request.Language}'.");
        }

        var limit = request.TimeLimit is { } asked && asked > TimeSpan.Zero && asked < _spec.Limits.WallClock ? asked : _spec.Limits.WallClock;
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            return await RunAsync(request, limit, ct).ConfigureAwait(false);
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
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        var path = SandboxPath.Check(name);
        ArgumentOutOfRangeException.ThrowIfNegative(length);
        if (length > _spec.Limits.FileBytes)
        {
            throw new PermanentPortException($"The file '{path}' is {length} bytes, above the sandbox's limit of {_spec.Limits.FileBytes} bytes a file ({nameof(SandboxLimits.FileBytes)}).");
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
            await _provider.ExtractAsync(Id, ContainerLanguage.WorkFolder, archive, ct).ConfigureAwait(false);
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
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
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
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        var path = SandboxPath.Check(name);
        TarEntry? entry;
        try
        {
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

        var copy = new MemoryStream((int)entry.Length);
        await entry.DataStream.CopyToAsync(copy, ct).ConfigureAwait(false);
        copy.Position = 0;
        return copy;
    }

    /// <summary>Removes the container and its volume.</summary>
    /// <returns>A task that completes when they are removed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        // The gate is not disposed of: an execution still running when the provider is disposed of releases it afterwards.
        _provider.Forget(this);
        await _provider.RemoveAsync(Id, _volume).ConfigureAwait(false);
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
            await Client.Containers.RestartContainerAsync(Id, new ContainerRestartParameters { WaitBeforeKillSeconds = 0 }, CancellationToken.None).ConfigureAwait(false);
            throw;
        }

        using var reading = new CancellationTokenSource();
        var output = ContainerOutput.ReadAsync(stream, _spec.Limits.OutputBytes, reading.Token);
        bool timedOut;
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
                await Client.Containers.RestartContainerAsync(Id, new ContainerRestartParameters { WaitBeforeKillSeconds = 0 }, CancellationToken.None).ConfigureAwait(false);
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
        var exitCode = timedOut ? 137 : await _provider.ExitCodeAsync(exec.ID, ct).ConfigureAwait(false);
        var result = timedOut ? null : await ResultAsync(ct).ConfigureAwait(false);
        var reached = new List<string>();
        if (timedOut)
        {
            reached.Add(nameof(SandboxLimits.WallClock));
        }

        if (streams.Truncated)
        {
            reached.Add(nameof(SandboxLimits.OutputBytes));
        }

        return new SandboxExecution((int)exitCode, streams.Output, streams.Error, result, time.GetElapsedTime(started), timedOut, streams.Truncated) { LimitsReached = reached };
    }

    // The runner, the program and its inputs, owned by root and read-only to the program.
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
            File(writer, "run/" + _language.RunnerFile, _language.RunnerSource);
            File(writer, "run/" + _language.CodeFile, request.Code);
            File(writer, "run/inputs.json", inputs.ToJsonString());
        }

        archive.Position = 0;
        return archive;
    }

    private static void File(TarWriter writer, string name, string text) =>
        writer.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, name) { Uid = 0, Gid = 0, Mode = ReadOnlyFile, DataStream = new MemoryStream(Encoding.UTF8.GetBytes(text)) });

    // What main returned, written by the runner; null when it returned nothing, or what it wrote is not JSON or is above the file limit.
    private async Task<JsonElement?> ResultAsync(CancellationToken ct)
    {
        TarEntry? entry;
        try
        {
            entry = await SingleEntryAsync(ContainerLanguage.ResultFile, "the result", ct).ConfigureAwait(false);
        }
        catch (PermanentPortException)
        {
            return null;
        }

        if (entry is null || entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.DataStream is null)
        {
            return null;
        }

        using var reader = new StreamReader(entry.DataStream, Encoding.UTF8);
        var text = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        try
        {
            return JsonElement.Parse(text);
        }
        catch (JsonException)
        {
            return null;
        }
    }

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

        if (response.Stat is { } stat && stat.Size > _spec.Limits.FileBytes)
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
            var room = _spec.Limits.FileBytes + 64 * 1024;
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
        if (entry is not null && entry.Length > _spec.Limits.FileBytes)
        {
            throw TooLarge(shown, entry.Length);
        }

        return entry;
    }

    private PermanentPortException TooLarge(string shown, long length) =>
        new($"The file '{shown}' is {length} bytes or more, above the sandbox's limit of {_spec.Limits.FileBytes} bytes a file ({nameof(SandboxLimits.FileBytes)}).");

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
}
