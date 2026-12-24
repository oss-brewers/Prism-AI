using System.Collections.Concurrent;
using System.Formats.Tar;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Docker.DotNet;
using Docker.DotNet.Models;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Sandbox.Container;

/// <summary>The container sandbox provider (design 10, section 7; SBX-8, SBX-12), adapted from Prism-RAG's <c>ContainerSandbox</c>. Each sandbox
/// is a hardened container (<see cref="ContainerHardening"/>) of its own, with a fresh volume, that lives until the sandbox is disposed of:
/// programs run in it one at a time by <c>exec</c>, are stopped at the wall-clock limit by restarting the container, and files go in and out as
/// archives with size and path checks. The isolation level is measured for every sandbox: the runtime the engine gave its container, unless the
/// kernel it sees is the engine host's (design 10, section 2). A small pool keeps created containers that have never run code. What a process
/// that died left behind is removed by the sweep, by the expiry each container and volume is labelled with.</summary>
/// <remarks>Sessions, the network list and the limits that are named in a result beyond time and output join with WP-6.3: this provider keeps
/// nothing between acquisitions (it does not declare <see cref="SandboxCapabilities.Sessions"/>), and refuses a network list.</remarks>
public sealed class ContainerSandboxProvider : ISandboxProvider, IAsyncDisposable
{
    /// <summary>The provider's id, which <c>Prism:Agents:Sandbox:Provider</c> names.</summary>
    public const string ProviderId = "container";

    private const int PoolKeys = 4;
    private readonly ContainerSandboxOptions _options;
    private readonly TimeProvider _time;
    private readonly Lazy<DockerClient> _client;
    private readonly ConcurrentDictionary<string, ContainerSandbox> _live = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<PoolKey, ConcurrentQueue<Prepared>> _pool = new();
    private readonly SemaphoreSlim _refill = new(1, 1);
    private readonly SandboxPlatformDescriptor _platform;
    private readonly object _infoLock = new();
    private Task<SystemInfoResponse>? _info;
    private int _disposed;

    /// <summary>Creates the provider.</summary>
    /// <param name="options">The settings; refused when an image is not pinned or the runtime is not supported here.</param>
    /// <param name="timeProvider">The clock of the time limits and expiries; the system's when null.</param>
    public ContainerSandboxProvider(ContainerSandboxOptions options, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = ContainerSandboxOptionsValidator.Collect(options);
        if (errors.Count > 0)
        {
            throw new AgentConfigurationException(errors);
        }

        _options = options;
        _time = timeProvider ?? TimeProvider.System;
        _platform = SandboxPlatformDescriptor.Current(options.Endpoint);
        _client = new Lazy<DockerClient>(() =>
        {
            var builder = new DockerClientBuilder().WithTimeout(options.EngineTimeout);
            return (options.Endpoint is null ? builder : builder.WithEndpoint(options.Endpoint)).Build();
        });
        Descriptor = new SandboxProviderDescriptor
        {
            Id = ProviderId,
            Languages = [.. ContainerLanguage.All.Select(l => l.Name)],
            Capabilities = SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput,
            Platforms = ["linux", "windows", "osx"],
            ConfiguredIsolation = ContainerRuntimeSelector.LevelOf(options.Runtime),
        };
    }

    /// <inheritdoc />
    public SandboxProviderDescriptor Descriptor { get; }

    /// <summary>The settings.</summary>
    public ContainerSandboxOptions Options => _options;

    internal DockerClient Client => _client.Value;

    internal TimeProvider Time => _time;

    internal int LiveCount => _live.Count;

    internal int PooledCount => _pool.Values.Sum(q => q.Count);

    /// <inheritdoc />
    public async ValueTask<SandboxIsolation> ProbeIsolationAsync(CancellationToken ct)
    {
        var spec = new SandboxSpec(TenantId.System, SessionId.New(_time), ContainerLanguage.Python.Name, SandboxIsolation.SharedKernel, SandboxLimits.Default,
            SandboxNetwork.None, TimeSpan.FromMinutes(1));
        await using var sandbox = await CreateAsync(spec, ContainerLanguage.Python, fromPool: false, ct).ConfigureAwait(false);
        return sandbox.Isolation;
    }

    /// <inheritdoc />
    public async ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var language = ContainerLanguage.Find(spec.Language)
            ?? throw new PermanentPortException($"The container sandbox runs {string.Join(" and ", ContainerLanguage.All.Select(l => l.Name))}, not '{spec.Language}'.");
        if (!spec.Network.IsClosed)
        {
            throw new CapabilityNotSupportedException(nameof(SandboxCapabilities.NetworkAllowList),
                "The container sandbox cannot yet enforce a list of network destinations (design 10, section 5), so it refuses one rather than open the network.");
        }

        if (spec.Limits.NotPositive() is { Count: > 0 } bad)
        {
            throw new ArgumentException($"The limits {string.Join(", ", bad)} are not positive.", nameof(spec));
        }

        // The runtime's name bounds the level a sandbox can be measured at, so a minimum above it is refused before anything is made.
        var configured = ContainerRuntimeSelector.LevelOf(_options.Runtime);
        if (!configured.Satisfies(spec.MinimumIsolation))
        {
            throw TooLow(spec, configured, "its runtime");
        }

        var sandbox = await CreateAsync(spec, language, fromPool: _options.WarmPool > 0, ct).ConfigureAwait(false);
        if (!sandbox.Isolation.Satisfies(spec.MinimumIsolation))
        {
            await sandbox.DisposeAsync().ConfigureAwait(false);
            throw TooLow(spec, sandbox.Isolation, "the measured level of its sandbox");
        }

        return sandbox;
    }

    /// <inheritdoc />
    public async ValueTask<SandboxHealth> CheckHealthAsync(CancellationToken ct)
    {
        try
        {
            await Client.System.PingAsync(ct).ConfigureAwait(false);
            await CheckRuntimeAsync(ct).ConfigureAwait(false);
            return SandboxHealth.Ok;
        }
        catch (PortException refused)
        {
            return new SandboxHealth(false, refused.Message);
        }
        catch (Exception failure) when (IsEngineFailure(failure))
        {
            return new SandboxHealth(false, $"The container engine does not answer ({failure.GetType().Name}).");
        }
    }

    /// <summary>Removes every container and volume of the provider whose expiry has passed, made by this process or by one that died, except
    /// those this provider holds (design 10, section 3).</summary>
    /// <param name="ct">Cancels the sweep.</param>
    /// <returns>How many containers were removed.</returns>
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        var now = _time.GetUtcNow().ToUnixTimeSeconds();
        var held = _live.Keys.Concat(_pool.Values.SelectMany(q => q.Select(p => p.Id))).ToHashSet(StringComparer.Ordinal);
        var filter = new Dictionary<string, IDictionary<string, bool>> { ["label"] = new Dictionary<string, bool> { [ContainerHardening.Label] = true } };
        try
        {
            var removed = 0;
            var containers = await Client.Containers.ListContainersAsync(new ContainersListParameters { All = true, Filters = filter }, ct).ConfigureAwait(false);
            foreach (var container in containers.Where(c => !held.Contains(c.ID) && Expired(c.Labels, now)))
            {
                await RemoveAsync(container.ID, container.Labels.TryGetValue(ContainerHardening.VolumeLabel, out var volume) ? volume : null).ConfigureAwait(false);
                removed++;
            }

            var volumes = await Client.Volumes.ListAsync(new VolumesListParameters { Filters = filter }, ct).ConfigureAwait(false);
            foreach (var volume in (volumes.Volumes ?? []).Where(v => Expired(v.Labels, now)))
            {
                await RemoveVolumeAsync(volume.Name).ConfigureAwait(false);
            }

            return removed;
        }
        catch (Exception failure) when (IsEngineFailure(failure))
        {
            throw Unavailable("could not sweep its containers", failure);
        }
    }

    /// <summary>Removes every sandbox and pooled container of the provider, then closes its connection to the engine.</summary>
    /// <returns>A task that completes when they are removed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        foreach (var sandbox in _live.Values.ToList())
        {
            await sandbox.DisposeAsync().ConfigureAwait(false);
        }

        await DrainPoolAsync().ConfigureAwait(false);
        await _refill.WaitAsync().ConfigureAwait(false);
        await DrainPoolAsync().ConfigureAwait(false);
        if (_client.IsValueCreated)
        {
            _client.Value.Dispose();
        }

        _refill.Dispose();
    }

    internal static bool IsEngineFailure(Exception failure) =>
        failure is DockerApiException or HttpRequestException or IOException or TimeoutException or SocketException or UnauthorizedAccessException
        || (failure is TaskCanceledException cancelled && cancelled.InnerException is TimeoutException)
        || (failure is AggregateException many && many.InnerExceptions.Count > 0 && many.InnerExceptions.All(IsEngineFailure));

    internal static PortException Unavailable(string what, Exception failure) => failure switch
    {
        PortException port => port,
        TimeoutException or TaskCanceledException => new TimeoutPortException($"The container engine did not answer in time: the sandbox {what}.", failure),
        _ => new TransientPortException($"The container sandbox {what}: the engine failed ({failure.GetType().Name}: {failure.Message}).", failure),
    };

    internal void Forget(ContainerSandbox sandbox) => _live.TryRemove(sandbox.Id, out _);

    internal async Task RemoveAsync(string container, string? volume)
    {
        try
        {
            await Client.Containers.RemoveContainerAsync(container, new ContainerRemoveParameters { Force = true, RemoveVolumes = true }, CancellationToken.None).ConfigureAwait(false);
        }
        catch (DockerApiException)
        {
            // Already gone.
        }
        catch (Exception failure) when (IsEngineFailure(failure))
        {
            // The engine is gone; the sweep removes what is left, by its expiry.
        }

        if (!string.IsNullOrEmpty(volume))
        {
            await RemoveVolumeAsync(volume).ConfigureAwait(false);
        }
    }

    /// <summary>Runs a short command in a running sandbox as the unprivileged user, and returns its exit code and output.</summary>
    internal async Task<(long ExitCode, string Output)> RunAsync(string container, IReadOnlyList<string> command, CancellationToken ct)
    {
        var exec = await Client.Exec.CreateContainerExecAsync(container, new ContainerExecCreateParameters
        {
            Cmd = [.. command],
            User = $"{ContainerHardening.Nobody}:{ContainerHardening.Nobody}",
            WorkingDir = ContainerLanguage.WorkFolder,
            AttachStdout = true,
            AttachStderr = true,
        }, ct).ConfigureAwait(false);
        using var stream = await Client.Exec.StartContainerExecAsync(exec.ID, new ContainerExecStartParameters(), ct).ConfigureAwait(false);
        var read = await ContainerOutput.ReadAsync(stream, 64 * 1024, ct).ConfigureAwait(false);
        return (await ExitCodeAsync(exec.ID, ct).ConfigureAwait(false), read.Output);
    }

    /// <summary>The exit code of a finished execution; it may take a moment after its streams end.</summary>
    internal async Task<long> ExitCodeAsync(string exec, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            var inspected = await Client.Exec.InspectContainerExecAsync(exec, ct).ConfigureAwait(false);
            if (!inspected.Running && inspected.ExitCode is { } code)
            {
                return code;
            }

            if (attempt >= 40)
            {
                return inspected.ExitCode ?? -1;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(50), _time, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Writes an archive into a sandbox's volume, with the owners and modes its entries name: the engine's <c>CopyUIDGID</c> would give
    /// every entry to the container's user instead.</summary>
    internal Task ExtractAsync(string container, string path, Stream archive, CancellationToken ct) =>
        Client.Containers.ExtractArchiveToContainerAsync(container, new CopyToContainerParameters { Path = path, CopyUIDGID = false }, archive, ct);

    private static bool Expired(IDictionary<string, string>? labels, long now) =>
        labels is not null && labels.TryGetValue(ContainerHardening.ExpiresLabel, out var expires)
        && long.TryParse(expires, NumberStyles.Integer, CultureInfo.InvariantCulture, out var at) && at <= now;

    private static AgentException TooLow(SandboxSpec spec, SandboxIsolation available, string what) =>
        new(AgentErrorCatalogue.Create(AgentErrorCodes.SandboxIsolationTooLow,
            $"The sandbox of the tenant '{spec.Tenant}' needs the isolation level {spec.MinimumIsolation}, and the container provider gives {available} ({what}).",
            metadata: new Dictionary<string, object?> { ["required"] = spec.MinimumIsolation.ToString(), ["available"] = available.ToString(), ["provider"] = ProviderId }));

    private async Task<ContainerSandbox> CreateAsync(SandboxSpec spec, ContainerLanguage language, bool fromPool, CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) == 1, this);
        var key = new PoolKey(_options.ImageOf(language.Name), _options.Runtime ?? string.Empty, spec.Limits, language.Name);
        Prepared? prepared = null;
        try
        {
            await CheckRuntimeAsync(ct).ConfigureAwait(false);
            prepared = fromPool ? await TakePooledAsync(key).ConfigureAwait(false) : null;
            if (fromPool)
            {
                _ = RefillAsync(key, language);
            }

            if (prepared is not null && !await StartedAsync(prepared, ct).ConfigureAwait(false))
            {
                // Another host's sweep removed it, by its expiry: make one.
                prepared = null;
            }

            if (prepared is null)
            {
                prepared = await PrepareAsync(key, language, spec, ct).ConfigureAwait(false);
                await Client.Containers.StartContainerAsync(prepared.Id, new ContainerStartParameters(), ct).ConfigureAwait(false);
            }

            var isolation = await MeasureAsync(prepared.Id, language, ct).ConfigureAwait(false);
            var sandbox = new ContainerSandbox(this, prepared.Id, prepared.Volume, spec, language, key.Image, isolation);
            _live[sandbox.Id] = sandbox;
            if (Volatile.Read(ref _disposed) == 1)
            {
                await sandbox.DisposeAsync().ConfigureAwait(false);
                throw new ObjectDisposedException(nameof(ContainerSandboxProvider));
            }

            return sandbox;
        }
        catch (Exception failure) when (IsEngineFailure(failure) || failure is OperationCanceledException)
        {
            if (prepared is not null)
            {
                await RemoveAsync(prepared.Id, prepared.Volume).ConfigureAwait(false);
            }

            if (failure is OperationCanceledException && ct.IsCancellationRequested)
            {
                throw;
            }

            throw Unavailable("could not be made", failure);
        }
    }

    // A pooled container made less than half its maximum age ago; older ones are removed, so that none is near the expiry by which any host's
    // sweep removes it.
    private async Task<Prepared?> TakePooledAsync(PoolKey key)
    {
        var fresh = _time.GetUtcNow() - _options.MaxAge / 2;
        while (_pool.TryGetValue(key, out var queue) && queue.TryDequeue(out var pooled))
        {
            if (pooled.Made >= fresh)
            {
                return pooled;
            }

            await RemoveAsync(pooled.Id, pooled.Volume).ConfigureAwait(false);
        }

        return null;
    }

    // Starts a pooled container; false when it is gone.
    private async Task<bool> StartedAsync(Prepared prepared, CancellationToken ct)
    {
        try
        {
            await Client.Containers.StartContainerAsync(prepared.Id, new ContainerStartParameters(), ct).ConfigureAwait(false);
            return true;
        }
        catch (DockerContainerNotFoundException)
        {
            await RemoveVolumeAsync(prepared.Volume).ConfigureAwait(false);
            return false;
        }
    }

    // The level of a started sandbox (design 10, section 2): the runtime the engine gave its container, unless the kernel release the sandbox
    // sees is the engine host's.
    private async Task<SandboxIsolation> MeasureAsync(string container, ContainerLanguage language, CancellationToken ct)
    {
        var inspected = await Client.Containers.InspectContainerAsync(container, ct).ConfigureAwait(false);
        var host = await InfoAsync(ct).ConfigureAwait(false);
        var (exit, release) = await RunAsync(container, language.KernelRelease, ct).ConfigureAwait(false);
        return ContainerRuntimeSelector.Establish(inspected.HostConfig?.Runtime, exit == 0 ? release : null, host.KernelVersion);
    }

    private async Task CheckRuntimeAsync(CancellationToken ct)
    {
        if (!_platform.Supports(_options.Runtime, out var reason))
        {
            throw new PermanentPortException(reason);
        }

        if (_options.Runtime is { Length: > 0 } runtime)
        {
            var info = await InfoAsync(ct).ConfigureAwait(false);
            if (info.Runtimes is null || !info.Runtimes.ContainsKey(runtime.Trim()))
            {
                throw new PermanentPortException($"The container engine has no runtime '{runtime}' ({ContainerSandboxOptions.SectionName}:Runtime); it offers "
                    + $"{string.Join(", ", info.Runtimes?.Keys.Order(StringComparer.Ordinal) ?? Enumerable.Empty<string>())}. Install it, or leave the runtime empty.");
            }
        }
    }

    // The engine's information, read once; a failure is not kept, so that the next call asks again.
    private Task<SystemInfoResponse> InfoAsync(CancellationToken ct)
    {
        lock (_infoLock)
        {
            if (_info is null || _info.IsFaulted || _info.IsCanceled)
            {
                _info = Client.System.GetSystemInfoAsync(ct);
            }

            return _info;
        }
    }

    // A container that has its limits, its volume with the folders of a sandbox, and has never been started.
    private async Task<Prepared> PrepareAsync(PoolKey key, ContainerLanguage language, SandboxSpec? owner, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var expires = now.Add(_options.MaxAge).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var volume = $"prism-agents-sandbox-{Guid.CreateVersion7(now):N}";
        var labels = new Dictionary<string, string> { [ContainerHardening.Label] = "1", [ContainerHardening.ExpiresLabel] = expires };
        await Client.Volumes.CreateAsync(new VolumesCreateParameters { Name = volume, Labels = new Dictionary<string, string>(labels) }, ct).ConfigureAwait(false);
        labels[ContainerHardening.VolumeLabel] = volume;
        if (owner is not null)
        {
            labels[ContainerHardening.TenantLabel] = owner.Tenant.ToString();
            labels[ContainerHardening.SessionLabel] = owner.Session.ToString();
        }

        var parameters = ContainerHardening.Parameters(key.Image, language, key.Limits, key.Runtime, volume, labels, _options.SeccompProfile);
        CreateContainerResponse created;
        try
        {
            try
            {
                created = await Client.Containers.CreateContainerAsync(parameters, ct).ConfigureAwait(false);
            }
            catch (DockerImageNotFoundException)
            {
                // The image is fetched once, by its digest, and the container made again.
                await Client.Images.CreateImageAsync(new ImagesCreateParameters { FromImage = key.Image }, null, new Progress<JSONMessage>(), ct).ConfigureAwait(false);
                created = await Client.Containers.CreateContainerAsync(parameters, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            await RemoveVolumeAsync(volume).ConfigureAwait(false);
            throw;
        }

        try
        {
            using var skeleton = Skeleton();
            await ExtractAsync(created.ID, ContainerLanguage.Root, skeleton, ct).ConfigureAwait(false);
        }
        catch
        {
            await RemoveAsync(created.ID, volume).ConfigureAwait(false);
            throw;
        }

        return new Prepared(created.ID, volume, now);
    }

    // The folders of a sandbox's volume: the runner's, read-only to the program; the result's and the work folder, the program's own.
    private static MemoryStream Skeleton()
    {
        var archive = new MemoryStream();
        using (var writer = new TarWriter(archive, TarEntryFormat.Pax, leaveOpen: true))
        {
            Folder(writer, "run/", 0, ReadOnlyFolder);
            Folder(writer, "result/", ContainerHardening.Nobody, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Folder(writer, "work/", ContainerHardening.Nobody, ReadOnlyFolder | UnixFileMode.UserWrite);
        }

        archive.Position = 0;
        return archive;
    }

    internal const UnixFileMode ReadOnlyFolder = UnixFileMode.UserRead | UnixFileMode.UserExecute | UnixFileMode.GroupRead | UnixFileMode.GroupExecute | UnixFileMode.OtherRead | UnixFileMode.OtherExecute;

    internal static void Folder(TarWriter writer, string name, int owner, UnixFileMode mode) =>
        writer.WriteEntry(new PaxTarEntry(TarEntryType.Directory, name) { Uid = owner, Gid = owner, Mode = mode });

    // Keeps the pool of a key at its size, made ahead with no tenant; at most a few keys keep a pool, the oldest giving way.
    private async Task RefillAsync(PoolKey key, ContainerLanguage language)
    {
        try
        {
            if (Volatile.Read(ref _disposed) == 1 || !await _refill.WaitAsync(0).ConfigureAwait(false))
            {
                return;
            }
        }
        catch (ObjectDisposedException)
        {
            return;
        }

        try
        {
            var queue = _pool.GetOrAdd(key, _ => new ConcurrentQueue<Prepared>());
            foreach (var stale in _pool.Keys.Where(k => k != key).Skip(PoolKeys - 1).ToList())
            {
                if (_pool.TryRemove(stale, out var old))
                {
                    while (old.TryDequeue(out var dropped))
                    {
                        await RemoveAsync(dropped.Id, dropped.Volume).ConfigureAwait(false);
                    }
                }
            }

            while (queue.Count < _options.WarmPool && Volatile.Read(ref _disposed) == 0)
            {
                queue.Enqueue(await PrepareAsync(key, language, owner: null, CancellationToken.None).ConfigureAwait(false));
            }
        }
        catch (Exception failure) when (IsEngineFailure(failure) || failure is ObjectDisposedException or OperationCanceledException)
        {
            // A container made ahead is a convenience: the next acquisition makes its own. One made while the provider was disposed of is
            // removed by the sweep, by its expiry.
        }
        finally
        {
            _refill.Release();
        }
    }

    private async Task DrainPoolAsync()
    {
        foreach (var key in _pool.Keys.ToList())
        {
            if (_pool.TryRemove(key, out var queue))
            {
                while (queue.TryDequeue(out var prepared))
                {
                    await RemoveAsync(prepared.Id, prepared.Volume).ConfigureAwait(false);
                }
            }
        }
    }

    private async Task RemoveVolumeAsync(string volume)
    {
        try
        {
            await Client.Volumes.RemoveAsync(volume, true, CancellationToken.None).ConfigureAwait(false);
        }
        catch (DockerApiException failure) when (failure.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict)
        {
            // Already gone, or still being released by its container: the sweep removes it by its expiry.
        }
        catch (Exception failure) when (IsEngineFailure(failure))
        {
            // The engine is gone; the sweep removes it by its expiry.
        }
    }

    // What a container of the pool must match: its image, its runtime, its limits and its language.
    private sealed record PoolKey(string Image, string Runtime, SandboxLimits Limits, string Language);

    private sealed record Prepared(string Id, string Volume, DateTimeOffset Made);
}
