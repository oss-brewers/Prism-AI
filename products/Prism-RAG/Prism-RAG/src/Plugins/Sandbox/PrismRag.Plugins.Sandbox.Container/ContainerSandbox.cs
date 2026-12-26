using System.Collections.Concurrent;
using System.Diagnostics;
using System.Formats.Tar;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Docker.DotNet;
using Docker.DotNet.Models;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Plugins;
using PrismRag.Abstractions.Sandbox;
using PrismRag.Plugins.Sandbox.Container;
using PrismRag.Plugins.Sdk;

[assembly: PrismRagPlugin(typeof(ContainerSandboxPlugin))]

namespace PrismRag.Plugins.Sandbox.Container;

/// <summary>The deployment's defaults of the container sandbox; an administrator's settings override them.</summary>
public sealed class ContainerSandboxOptions
{
    /// <summary>The Docker Engine API's address, or null for the platform's default socket or pipe.</summary>
    public Uri? Endpoint { get; set; }

    /// <summary>The image Python runs in, pinned by digest.</summary>
    public string PythonImage { get; set; } = ContainerSandbox.DefaultPythonImage;

    /// <summary>The image JavaScript runs in, pinned by digest.</summary>
    public string JavaScriptImage { get; set; } = ContainerSandbox.DefaultJavaScriptImage;

    /// <summary>How long a run may take unless its request says less.</summary>
    public int TimeoutSeconds { get; set; } = 30;

    /// <summary>How much memory a run may use, in MiB.</summary>
    public int MemoryMb { get; set; } = 256;

    /// <summary>How many CPUs a run may use.</summary>
    public double Cpus { get; set; } = 1;

    /// <summary>How many processes a run may have.</summary>
    public int Processes { get; set; } = 64;

    /// <summary>The most standard output and standard error kept, each, in KiB.</summary>
    public int MaxOutputKb { get; set; } = 1024;

    /// <summary>The most bytes of files a run may leave, in MiB.</summary>
    public int MaxFilesMb { get; set; } = 10;

    /// <summary>A Docker network a run that asks for the network joins; empty for none, so no run reaches the network.</summary>
    public string Network { get; set; } = string.Empty;

    /// <summary>How many containers of each language are made ahead, ready to run.</summary>
    public int WarmPool { get; set; } = 1;
}

/// <summary>The container sandbox (FR-TOOL-020, FR-TOOL-021, NFR-SEC-011).</summary>
public sealed class ContainerSandboxPlugin() : PrismRagPluginBase(PluginId, "Container sandbox", PortId.Sandbox)
{
    /// <summary>The id of the plugin.</summary>
    public const string PluginId = "sandbox.container";

    /// <summary>The key that selects the provider.</summary>
    public const string ProviderKey = "container";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(ContainerSandboxOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.AddCodeSandbox<ContainerSandbox>(ProviderKey);
    }
}

/// <summary>
/// Runs each request in a short-lived container: the code, its inputs and its files go into a fresh volume mounted at
/// <c>/work</c> (inputs at <c>/work/in</c>); the code runs as <c>nobody</c> in <c>/work/out</c>, with no network, a
/// read-only root, no capabilities, a private <c>/tmp</c>, and limits on CPU, memory, processes and time; what it leaves
/// in <c>/work/out</c> comes back as files. A Python program may define <c>main(**inputs)</c>, a JavaScript one
/// <c>main(inputs)</c>; the value it returns is the result. The container and its volume are removed after the run.
/// </summary>
public sealed class ContainerSandbox(ContainerSandboxOptions options, TimeProvider timeProvider) : ICodeSandbox, IAsyncDisposable
{
    /// <summary>Python 3.13 (slim), pinned by the digest of its multi-platform index.</summary>
    public const string DefaultPythonImage = "python:3.13-slim@sha256:168d3a5d10f2152f8e8d77b6843ac82c22a846cfefeef7afdf9aa630404e82a7";

    /// <summary>Node.js 22 (slim), pinned by the digest of its multi-platform index.</summary>
    public const string DefaultJavaScriptImage = "node:22-slim@sha256:be979e5523c76fa4d5ca4ebd3099078f220aa47ec39c48ad5b5df9314debd6eb";

    /// <summary>The label every container and volume of the sandbox carries, with the time it was made.</summary>
    public const string Label = "prism.rag.sandbox";

    private const int NobodyId = 65534;

    private const string PythonRunner = """
        import json, sys, traceback
        with open('/work/inputs.json') as f:
            inputs = json.load(f)
        scope = {'__name__': '__sandbox__', 'inputs': inputs}
        with open('/work/main.py') as f:
            source = f.read()
        result = None
        try:
            exec(compile(source, 'main.py', 'exec'), scope)
            main = scope.get('main')
            result = main(**inputs) if callable(main) else None
        except SystemExit:
            raise
        except BaseException:
            traceback.print_exc()
            sys.stdout.flush()
            sys.exit(1)
        sys.stdout.flush()
        if result is not None:
            with open('/work/run/result.json', 'w') as f:
                json.dump(result, f)
        """;

    private const string JavaScriptRunner = """
        const fs = require('fs');
        const inputs = JSON.parse(fs.readFileSync('/work/inputs.json', 'utf8'));
        const source = fs.readFileSync('/work/main.js', 'utf8');
        (async () => {
          const module = { exports: {} };
          const body = new Function('module', 'exports', 'require', 'inputs', source + '\n;return typeof main === "function" ? main : (typeof module.exports === "function" ? module.exports : module.exports.main);');
          const main = body(module, module.exports, require, inputs);
          const result = typeof main === 'function' ? await main(inputs) : undefined;
          if (result !== undefined) fs.writeFileSync('/work/run/result.json', JSON.stringify(result));
        })().catch(error => { console.error(error && error.stack ? error.stack : String(error)); process.exitCode = 1; });
        """;

    private static readonly SandboxLanguage[] _languages =
    [
        new("python", "main.py", "run.py", PythonRunner, ["python", "-I", "-u", "/work/run.py"]),
        new("javascript", "main.js", "run.js", JavaScriptRunner, ["node", "/work/run.js"]),
    ];

    private readonly ConcurrentDictionary<string, DockerClient> _clients = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<Shape, ConcurrentQueue<Prepared>> _pool = new();
    private readonly ConcurrentDictionary<string, bool> _pruned = new(StringComparer.Ordinal);
    private readonly SemaphoreSlim _refill = new(1, 1);
    private int _disposed;

    /// <inheritdoc />
    public SandboxDescriptor Descriptor { get; } = new()
    {
        Id = ContainerSandboxPlugin.ProviderKey,
        DisplayName = "Container sandbox",
        Languages = [.. _languages.Select(language => language.Name)],
        Capabilities = SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput | SandboxCapabilities.NetworkAccess,
        MaximumTimeout = TimeSpan.FromMinutes(10),
        MaximumMemoryBytes = 4L * 1024 * 1024 * 1024,
        SettingsSchema = JsonSchemaDocument.Parse("""
            {"type":"object","properties":{
              "endpoint":{"type":"string","title":"Docker Engine API","description":"unix:///var/run/docker.sock, npipe://./pipe/docker_engine or tcp://host:2375; empty for the default"},
              "pythonImage":{"type":"string","title":"Python image","description":"Pinned by digest: name@sha256:…"},
              "javascriptImage":{"type":"string","title":"JavaScript image","description":"Pinned by digest: name@sha256:…"},
              "timeoutSeconds":{"type":"integer","title":"Time limit (s)","minimum":1,"maximum":600},
              "memoryMb":{"type":"integer","title":"Memory limit (MiB)","minimum":16,"maximum":4096},
              "cpus":{"type":"number","title":"CPUs","minimum":0.1,"maximum":16},
              "processes":{"type":"integer","title":"Process limit","minimum":8,"maximum":4096},
              "maxOutputKb":{"type":"integer","title":"Output limit (KiB)","minimum":1,"maximum":65536},
              "maxFilesMb":{"type":"integer","title":"File limit (MiB)","minimum":1,"maximum":1024},
              "network":{"type":"string","title":"Network","description":"A Docker network a run that asks for the network joins; empty for none"},
              "warmPool":{"type":"integer","title":"Warm containers per language","minimum":0,"maximum":16}
            }}
            """),
    };

    /// <inheritdoc />
    public async Task<SandboxResult> ExecuteAsync(SandboxRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var settings = Settings.From(options, request.Settings);
        var language = _languages.FirstOrDefault(candidate => string.Equals(candidate.Name, request.Language, StringComparison.OrdinalIgnoreCase))
            ?? throw new PermanentPortException($"The container sandbox runs {string.Join(" and ", _languages.Select(candidate => candidate.Name))}, not {request.Language}.");
        var timeout = TimeSpan.FromSeconds(Math.Min(request.Timeout?.TotalSeconds ?? settings.TimeoutSeconds, Descriptor.MaximumTimeout.TotalSeconds));
        var memory = Math.Min(request.MemoryLimitBytes ?? settings.MemoryMb * 1024L * 1024, Descriptor.MaximumMemoryBytes);
        var shape = new Shape(settings.Image(language), memory, settings.Cpus, settings.Processes, request.AllowNetwork ? settings.Network : string.Empty);
        var client = Client(settings.Endpoint);

        Prepared prepared;
        try
        {
            await PruneAsync(client, settings.Endpoint, cancellationToken).ConfigureAwait(false);
            prepared = Take(shape) ?? await PrepareAsync(client, shape, language, cancellationToken).ConfigureAwait(false);
        }
        catch (DockerApiException failure)
        {
            throw new TransientPortException($"The container sandbox could not make a container: {failure.Message}", failure);
        }
        catch (HttpRequestException failure)
        {
            throw new TransientPortException($"The container sandbox cannot reach Docker: {failure.Message}", failure);
        }

        _ = RefillAsync(client, shape, language, settings.WarmPool);
        try
        {
            return await RunAsync(client, prepared, language, request, settings, timeout, cancellationToken).ConfigureAwait(false);
        }
        catch (DockerApiException failure)
        {
            throw new TransientPortException($"The container sandbox failed while running the code: {failure.Message}", failure);
        }
        finally
        {
            await RemoveAsync(client, prepared).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Client(options.Endpoint).System.PingAsync(cancellationToken).ConfigureAwait(false);
            return HealthReport.Healthy;
        }
        catch (Exception failure) when (failure is DockerApiException or HttpRequestException or IOException or TimeoutException or System.Net.Sockets.SocketException or UnauthorizedAccessException)
        {
            return HealthReport.Unhealthy($"Docker does not answer: {failure.Message}");
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        foreach (var (shape, queue) in _pool)
        {
            while (queue.TryDequeue(out var prepared))
            {
                await RemoveAsync(prepared.Client, prepared).ConfigureAwait(false);
            }

            _pool.TryRemove(shape, out _);
        }

        foreach (var client in _clients.Values)
        {
            client.Dispose();
        }

        _refill.Dispose();
    }

    // One client per address; its requests may wait as long as the longest run.
    private DockerClient Client(Uri? endpoint) =>
        _clients.GetOrAdd(endpoint?.ToString() ?? string.Empty, _ =>
        {
            var builder = new DockerClientBuilder().WithTimeout(Descriptor.MaximumTimeout + TimeSpan.FromMinutes(5));
            return (endpoint is null ? builder : builder.WithEndpoint(endpoint)).Build();
        });

    private Prepared? Take(Shape shape) => _pool.TryGetValue(shape, out var queue) && queue.TryDequeue(out var prepared) ? prepared : null;

    // Keeps the pool of a shape at its size; a container made ahead has its limits, its volume and no files yet.
    private async Task RefillAsync(DockerClient client, Shape shape, SandboxLanguage language, int size)
    {
        if (size <= 0 || Volatile.Read(ref _disposed) == 1 || !await _refill.WaitAsync(0).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            var queue = _pool.GetOrAdd(shape, _ => new ConcurrentQueue<Prepared>());
            while (queue.Count < size && Volatile.Read(ref _disposed) == 0)
            {
                queue.Enqueue(await PrepareAsync(client, shape, language, CancellationToken.None).ConfigureAwait(false));
            }
        }
        catch (Exception failure) when (failure is DockerApiException or HttpRequestException or IOException)
        {
            // A container made ahead is a convenience: the next run makes its own.
        }
        finally
        {
            _refill.Release();
        }
    }

    // Removes what an earlier process left behind: containers and volumes of the sandbox more than an hour old.
    private async Task PruneAsync(DockerClient client, Uri? endpoint, CancellationToken cancellationToken)
    {
        if (!_pruned.TryAdd(endpoint?.ToString() ?? string.Empty, true))
        {
            return;
        }

        var cutoff = timeProvider.GetUtcNow().AddHours(-1).ToUnixTimeSeconds();
        var stale = await client.Containers.ListContainersAsync(
            new ContainersListParameters { All = true, Filters = new Dictionary<string, IDictionary<string, bool>> { ["label"] = new Dictionary<string, bool> { [Label] = true } } },
            cancellationToken).ConfigureAwait(false);
        foreach (var container in stale.Where(container => container.Labels.TryGetValue(Label, out var made) && long.TryParse(made, CultureInfo.InvariantCulture, out var seconds) && seconds < cutoff))
        {
            await RemoveAsync(client, new Prepared(client, container.ID, container.Labels.TryGetValue(Label + ".volume", out var volume) ? volume : string.Empty)).ConfigureAwait(false);
        }
    }

    private async Task<Prepared> PrepareAsync(DockerClient client, Shape shape, SandboxLanguage language, CancellationToken cancellationToken)
    {
        var made = timeProvider.GetUtcNow().ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var volume = $"prismrag-sandbox-{Guid.CreateVersion7(timeProvider.GetUtcNow()):N}";
        await client.Volumes.CreateAsync(new VolumesCreateParameters { Name = volume, Labels = new Dictionary<string, string> { [Label] = made } }, cancellationToken).ConfigureAwait(false);
        var parameters = new CreateContainerParameters
        {
            Image = shape.Image,
            Cmd = [.. language.Command],
            User = $"{NobodyId}:{NobodyId}",
            WorkingDir = "/work/out",
            Env = ["HOME=/tmp", "PYTHONDONTWRITEBYTECODE=1", "PYTHONUNBUFFERED=1", "NODE_OPTIONS=--max-old-space-size=" + Math.Max(16, shape.Memory / (1024 * 1024) * 3 / 4).ToString(CultureInfo.InvariantCulture)],
            AttachStdout = true,
            AttachStderr = true,
            NetworkDisabled = shape.Network.Length == 0,
            Labels = new Dictionary<string, string> { [Label] = made, [Label + ".volume"] = volume },
            HostConfig = new HostConfig
            {
                NetworkMode = shape.Network.Length == 0 ? "none" : shape.Network,
                ReadonlyRootfs = true,
                CapDrop = ["ALL"],
                SecurityOpt = ["no-new-privileges"],
                Memory = shape.Memory,
                MemorySwap = shape.Memory,
                NanoCPUs = (long)(shape.Cpus * 1_000_000_000),
                PidsLimit = shape.Processes,
                Tmpfs = new Dictionary<string, string> { ["/tmp"] = "rw,noexec,nosuid,size=64m" },
                Mounts = [new Mount { Type = "volume", Source = volume, Target = "/work" }],
                LogConfig = new LogConfig { Type = "none" },
            },
        };

        CreateContainerResponse created;
        try
        {
            created = await client.Containers.CreateContainerAsync(parameters, cancellationToken).ConfigureAwait(false);
        }
        catch (DockerImageNotFoundException)
        {
            // The image is fetched once, by its digest, and the container made again.
            await client.Images.CreateImageAsync(new ImagesCreateParameters { FromImage = shape.Image }, null, new Progress<JSONMessage>(), cancellationToken).ConfigureAwait(false);
            created = await client.Containers.CreateContainerAsync(parameters, cancellationToken).ConfigureAwait(false);
        }

        return new Prepared(client, created.ID, volume);
    }

    private async Task<SandboxResult> RunAsync(DockerClient client, Prepared prepared, SandboxLanguage language, SandboxRequest request, Settings settings, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using (var archive = Archive(language, request))
        {
            await client.Containers.ExtractArchiveToContainerAsync(prepared.Id, new CopyToContainerParameters { Path = "/work", CopyUIDGID = true }, archive, cancellationToken).ConfigureAwait(false);
        }

        var clock = Stopwatch.StartNew();
        var stream = await client.Containers.AttachContainerAsync(prepared.Id, new ContainerAttachParameters { Stream = true, Stdout = true, Stderr = true }, cancellationToken).ConfigureAwait(false);
        var timedOut = false;
        long exitCode;
        string output;
        string error;
        try
        {
            await client.Containers.StartContainerAsync(prepared.Id, new ContainerStartParameters(), cancellationToken).ConfigureAwait(false);
            var reading = ReadAsync(stream, settings.MaxOutputKb * 1024, cancellationToken);
            var waiting = client.Containers.WaitContainerAsync(prepared.Id, cancellationToken);
            try
            {
                if (await Task.WhenAny(waiting, Task.Delay(timeout, timeProvider, cancellationToken)).ConfigureAwait(false) != waiting)
                {
                    timedOut = true;
                    await KillAsync(client, prepared.Id).ConfigureAwait(false);
                }

                exitCode = (await waiting.ConfigureAwait(false)).StatusCode;
            }
            catch (OperationCanceledException)
            {
                await KillAsync(client, prepared.Id).ConfigureAwait(false);
                await reading.ConfigureAwait(false);
                throw;
            }

            (output, error) = await reading.ConfigureAwait(false);
        }
        finally
        {
            stream.Dispose();
        }

        clock.Stop();
        var state = (await client.Containers.InspectContainerAsync(prepared.Id, CancellationToken.None).ConfigureAwait(false)).State;
        if (state?.OOMKilled == true)
        {
            error += "\n[the sandbox stopped the code: it used more memory than its limit]";
        }

        if (timedOut)
        {
            error += $"\n[the sandbox stopped the code: it ran longer than {timeout.TotalSeconds.ToString(CultureInfo.InvariantCulture)} s]";
        }

        var result = await ReadFileAsync(client, prepared.Id, "/work/run/result.json", 16 * 1024 * 1024).ConfigureAwait(false);
        var files = await ReadFilesAsync(client, prepared.Id, settings.MaxFilesMb * 1024L * 1024).ConfigureAwait(false);
        return new SandboxResult(timedOut && exitCode == 0 ? 137 : (int)exitCode, output, error)
        {
            Result = result is null ? null : Encoding.UTF8.GetString(result),
            Files = files,
            Duration = clock.Elapsed,
            TimedOut = timedOut,
        };
    }

    // The work folder as a tar: the runner, the code and the inputs read-only, the input files under in/, and out/ and run/ the code's own.
    private static MemoryStream Archive(SandboxLanguage language, SandboxRequest request)
    {
        var inputs = new JsonObject();
        foreach (var (name, value) in request.Inputs)
        {
            inputs[name] = Parse(value);
        }

        var archive = new MemoryStream();
        using (var writer = new TarWriter(archive, TarEntryFormat.Pax, leaveOpen: true))
        {
            Add(writer, language.Runner, Encoding.UTF8.GetBytes(language.RunnerSource), 0, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            Add(writer, language.CodeFile, Encoding.UTF8.GetBytes(request.Code), 0, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            Add(writer, "inputs.json", Encoding.UTF8.GetBytes(inputs.ToJsonString()), 0, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            Directory(writer, "in/", 0);
            foreach (var file in request.Files)
            {
                Add(writer, "in/" + SafeName(file.Name), file.Content.ToArray(), 0, UnixFileMode.UserRead | UnixFileMode.GroupRead | UnixFileMode.OtherRead);
            }

            Directory(writer, "out/", NobodyId);
            Directory(writer, "run/", NobodyId);
        }

        archive.Position = 0;
        return archive;
    }

    private static void Add(TarWriter writer, string name, byte[] content, int owner, UnixFileMode mode)
    {
        var entry = new PaxTarEntry(TarEntryType.RegularFile, name) { Uid = owner, Gid = owner, Mode = mode, DataStream = new MemoryStream(content) };
        writer.WriteEntry(entry);
    }

    private static void Directory(TarWriter writer, string name, int owner) =>
        writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, name)
        {
            Uid = owner,
            Gid = owner,
            Mode = owner == 0
                ? UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute
                : UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute,
        });

    private static string SafeName(string name)
    {
        var file = Path.GetFileName(name.Replace('\\', '/'));
        return string.IsNullOrWhiteSpace(file) || file is "." or ".." ? "file" : file;
    }

    private static JsonNode? Parse(string value)
    {
        try
        {
            return JsonNode.Parse(value);
        }
        catch (JsonException)
        {
            return JsonValue.Create(value);
        }
    }

    // Standard output and standard error, each kept to the limit; the rest is read and dropped, so the code is not blocked.
    private static async Task<(string Output, string Error)> ReadAsync(MultiplexedStream stream, int limit, CancellationToken cancellationToken)
    {
        var output = new MemoryStream();
        var error = new MemoryStream();
        var (outputCut, errorCut) = (false, false);
        var buffer = new byte[81920];
        try
        {
            while (true)
            {
                var read = await stream.ReadOutputAsync(buffer, 0, buffer.Length, cancellationToken).ConfigureAwait(false);
                if (read.EOF)
                {
                    break;
                }

                var target = read.Target == MultiplexedStream.TargetStream.StandardError ? error : output;
                var room = (int)Math.Max(0, limit - target.Length);
                await target.WriteAsync(buffer.AsMemory(0, Math.Min(room, read.Count)), CancellationToken.None).ConfigureAwait(false);
                if (read.Count > room)
                {
                    if (target == error)
                    {
                        errorCut = true;
                    }
                    else
                    {
                        outputCut = true;
                    }
                }
            }
        }
        catch (Exception failure) when (failure is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The container was killed while it wrote, or the run was cancelled: what was read is kept.
        }

        return (Text(output, outputCut), Text(error, errorCut));
    }

    private static string Text(MemoryStream stream, bool cut) =>
        Encoding.UTF8.GetString(stream.GetBuffer(), 0, (int)stream.Length) + (cut ? "\n[output truncated]" : string.Empty);

    private static async Task<byte[]?> ReadFileAsync(DockerClient client, string id, string path, long limit)
    {
        var files = await ReadArchiveAsync(client, id, path, limit).ConfigureAwait(false);
        return files.Count == 1 ? files[0].Content.ToArray() : null;
    }

    private static Task<IReadOnlyList<SandboxFile>> ReadFilesAsync(DockerClient client, string id, long limit) => ReadArchiveAsync(client, id, "/work/out/.", limit);

    // The regular files under a path of the stopped container, flattened to their names, to the byte limit.
    private static async Task<IReadOnlyList<SandboxFile>> ReadArchiveAsync(DockerClient client, string id, string path, long limit)
    {
        ContainerArchiveResponse response;
        try
        {
            response = await client.Containers.GetArchiveFromContainerAsync(id, new ContainerPathStatParameters { Path = path }, false, CancellationToken.None).ConfigureAwait(false);
        }
        catch (DockerApiException failure) when (failure.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return [];
        }

        var files = new List<SandboxFile>();
        long total = 0;
        if (response.Stream is not { } archive)
        {
            return files;
        }

        await using (archive.ConfigureAwait(false))
        {
            await using var reader = new TarReader(archive);
            while (await reader.GetNextEntryAsync(copyData: true).ConfigureAwait(false) is { } entry)
            {
                if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || entry.DataStream is null)
                {
                    continue;
                }

                total += entry.Length;
                if (total > limit)
                {
                    break;
                }

                using var content = new MemoryStream();
                await entry.DataStream.CopyToAsync(content).ConfigureAwait(false);
                files.Add(new SandboxFile(Path.GetFileName(entry.Name), content.ToArray()));
            }
        }

        return files;
    }

    private static async Task KillAsync(DockerClient client, string id)
    {
        try
        {
            await client.Containers.KillContainerAsync(id, new ContainerKillParameters { Signal = "SIGKILL" }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (DockerApiException)
        {
            // It ended on its own in the meantime.
        }
    }

    private static async Task RemoveAsync(DockerClient client, Prepared prepared)
    {
        try
        {
            await client.Containers.RemoveContainerAsync(prepared.Id, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (DockerApiException)
        {
            // Already gone.
        }

        if (prepared.Volume.Length > 0)
        {
            try
            {
                await client.Volumes.RemoveAsync(prepared.Volume, true, CancellationToken.None).ConfigureAwait(false);
            }
            catch (DockerApiException)
            {
                // Already gone, or still being released; the next prune removes it.
            }
        }
    }

    private sealed record SandboxLanguage(string Name, string CodeFile, string Runner, string RunnerSource, IReadOnlyList<string> Command);

    // What a container made ahead must match: its image and its limits.
    private sealed record Shape(string Image, long Memory, double Cpus, int Processes, string Network);

    private sealed record Prepared(DockerClient Client, string Id, string Volume);

    // The deployment's options with an administrator's settings over them.
    private sealed record Settings(Uri? Endpoint, string PythonImage, string JavaScriptImage, int TimeoutSeconds, int MemoryMb, double Cpus, int Processes, int MaxOutputKb, int MaxFilesMb, string Network, int WarmPool)
    {
        public static Settings From(ContainerSandboxOptions options, IReadOnlyDictionary<string, string> given) => new(
            given.TryGetValue("endpoint", out var endpoint) && Uri.TryCreate(endpoint, UriKind.Absolute, out var address) ? address : options.Endpoint,
            Text(given, "pythonImage") ?? options.PythonImage,
            Text(given, "javascriptImage") ?? options.JavaScriptImage,
            Number(given, "timeoutSeconds", options.TimeoutSeconds),
            Number(given, "memoryMb", options.MemoryMb),
            given.TryGetValue("cpus", out var cpus) && double.TryParse(cpus, NumberStyles.Float, CultureInfo.InvariantCulture, out var count) ? count : options.Cpus,
            Number(given, "processes", options.Processes),
            Number(given, "maxOutputKb", options.MaxOutputKb),
            Number(given, "maxFilesMb", options.MaxFilesMb),
            given.TryGetValue("network", out var network) ? network : options.Network,
            Number(given, "warmPool", options.WarmPool));

        public string Image(SandboxLanguage language) => language.Name == "python" ? PythonImage : JavaScriptImage;

        private static string? Text(IReadOnlyDictionary<string, string> given, string name) =>
            given.TryGetValue(name, out var value) && !string.IsNullOrWhiteSpace(value) ? value : null;

        private static int Number(IReadOnlyDictionary<string, string> given, string name, int fallback) =>
            given.TryGetValue(name, out var value) && int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : fallback;
    }
}
