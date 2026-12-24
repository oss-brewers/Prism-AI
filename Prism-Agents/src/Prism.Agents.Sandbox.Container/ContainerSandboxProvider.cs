using System.Collections.Concurrent;
using System.Formats.Tar;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Docker.DotNet;
using Docker.DotNet.Models;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Sandbox.Container;

/// <summary>The container sandbox provider (design 10, sections 3 to 7; SBX-4 to SBX-8, SBX-12), adapted from Prism-RAG's <c>ContainerSandbox</c>.
/// Each sandbox is a hardened container (<see cref="ContainerHardening"/>) of its own, with a fresh volume, kept for its tenant, session and
/// language between acquisitions (<see cref="SandboxCapabilities.Sessions"/>): programs run in it one at a time by <c>exec</c>, in an
/// interpreter that keeps what earlier programs defined, are stopped at the wall-clock limit by restarting the container, and files go in and
/// out as archives with size, count and path checks. A sandbox is removed with its files when its session ends
/// (<see cref="EndSessionAsync"/>), when it has gone unused for its idle limit, and before the expiry it is labelled with; it is never given to
/// another session or tenant. With a network list, a sandbox joins an internal network whose one neighbour is an egress proxy the provider
/// starts for it, which reaches the listed destinations alone (<see cref="ContainerEgress"/>). The isolation level is measured for every sandbox:
/// the runtime the engine gave its container, unless the kernel it sees is the engine host's (design 10, section 2). A small pool keeps created
/// containers that have never run code. What a process that died left behind is removed by the sweep, by the expiry each container, volume and
/// network is labelled with.</summary>
public sealed class ContainerSandboxProvider : ISandboxProvider, IAsyncDisposable
{
    /// <summary>The provider's id, which <c>Prism:Agents:Sandbox:Provider</c> names.</summary>
    public const string ProviderId = "container";

    /// <summary>How long before its expiry a kept sandbox is removed, and is no longer leased for an execution that might outlast it.</summary>
    internal static readonly TimeSpan ExpiryMargin = TimeSpan.FromMinutes(1);

    /// <summary>How often the reaper looks for sandboxes past their idle limit or near their expiry.</summary>
    internal static readonly TimeSpan ReapInterval = TimeSpan.FromSeconds(15);

    /// <summary>What a refusal for want of room tells the caller to wait.</summary>
    internal static readonly TimeSpan RetryAfter = TimeSpan.FromSeconds(5);

    private const int PoolKeys = 4;
    private readonly ContainerSandboxOptions _options;
    private readonly TimeProvider _time;
    private readonly Lazy<DockerClient> _client;
    private readonly ConcurrentDictionary<string, ContainerSandbox> _live = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<SessionKey, ContainerSandbox> _sessions = new();
    private readonly ConcurrentDictionary<PoolKey, ConcurrentQueue<Prepared>> _pool = new();
    private readonly SemaphoreSlim _refill = new(1, 1);
    private readonly SemaphoreSlim _reaping = new(1, 1);
    private readonly SandboxPlatformDescriptor _platform;
    private readonly Func<IPAddress, bool> _addressRule;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolve;
    private readonly string _egressName;
    private readonly ITimer _reaper;
    private readonly object _infoLock = new();
    private readonly Lock _capacity = new();
    private readonly Dictionary<TenantId, int> _reserved = [];
    private int _reservedTotal;
    private Task<SystemInfoResponse>? _info;
    private Task? _egressNetwork;
    private int _disposed;

    /// <summary>Creates the provider.</summary>
    /// <param name="options">The settings; refused when an image is not pinned or the runtime is not supported here.</param>
    /// <param name="timeProvider">The clock of the time limits, idle limits and expiries; the system's when null.</param>
    public ContainerSandboxProvider(ContainerSandboxOptions options, TimeProvider? timeProvider = null)
        : this(options, timeProvider, null, null, null)
    {
    }

    /// <summary>Creates the provider with the egress proxy's address rule and resolver replaced, for tests.</summary>
    /// <param name="options">The settings.</param>
    /// <param name="timeProvider">The clock; the system's when null.</param>
    /// <param name="addressRule">Which addresses the proxy may connect to; the outbound guard's rule, <see cref="PublicAddress.IsPublic"/>, when null.</param>
    /// <param name="resolve">The resolver of the destinations' names; the system's when null.</param>
    /// <param name="egressNetwork">The egress network of the proxies; <see cref="ContainerEgress.EgressNetwork"/> when null.</param>
    internal ContainerSandboxProvider(ContainerSandboxOptions options, TimeProvider? timeProvider, Func<IPAddress, bool>? addressRule,
        Func<string, CancellationToken, Task<IPAddress[]>>? resolve, string? egressNetwork = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        var errors = ContainerSandboxOptionsValidator.Collect(options);
        if (errors.Count > 0)
        {
            throw new AgentConfigurationException(errors);
        }

        _options = options;
        _time = timeProvider ?? TimeProvider.System;
        _addressRule = addressRule ?? PublicAddress.IsPublic;
        _resolve = resolve ?? ((host, ct) => Dns.GetHostAddressesAsync(host, ct));
        _egressName = egressNetwork ?? ContainerEgress.EgressNetwork;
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
            Capabilities = SandboxCapabilities.FileInput | SandboxCapabilities.FileOutput | SandboxCapabilities.Sessions | SandboxCapabilities.NetworkAllowList,
            Platforms = ["linux", "windows", "osx"],
            ConfiguredIsolation = ContainerRuntimeSelector.LevelOf(options.Runtime),
        };
        _reaper = _time.CreateTimer(_ => _ = ReapAsync(watch: true), null, ReapInterval, ReapInterval);
    }

    /// <inheritdoc />
    public SandboxProviderDescriptor Descriptor { get; }

    /// <summary>The settings.</summary>
    public ContainerSandboxOptions Options => _options;

    internal DockerClient Client => _client.Value;

    internal TimeProvider Time => _time;

    internal int LiveCount => _live.Count;

    internal int PooledCount => _pool.Values.Sum(q => q.Count);

    internal int SessionCount => _sessions.Count;

    /// <inheritdoc />
    public async ValueTask<SandboxIsolation> ProbeIsolationAsync(CancellationToken ct)
    {
        var spec = new SandboxSpec(TenantId.System, SessionId.New(_time), ContainerLanguage.Python.Name, SandboxIsolation.SharedKernel, SandboxLimits.Default,
            SandboxNetwork.None, TimeSpan.FromMinutes(1));
        var sandbox = await CreateAsync(spec, ContainerLanguage.Python, fromPool: false, ct).ConfigureAwait(false);
        await sandbox.DisposeAsync().ConfigureAwait(false);
        return sandbox.Isolation;
    }

    /// <inheritdoc />
    public async ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var language = ContainerLanguage.Find(spec.Language)
            ?? throw new PermanentPortException($"The container sandbox runs {string.Join(" and ", ContainerLanguage.All.Select(l => l.Name))}, not '{spec.Language}'.");
        if (spec.Limits.NotPositive() is { Count: > 0 } bad)
        {
            throw new ArgumentException($"The limits {string.Join(", ", bad)} are not positive.", nameof(spec));
        }

        if (spec.IdleLimit <= TimeSpan.Zero)
        {
            throw new ArgumentException("The idle limit is not positive.", nameof(spec));
        }

        // The runtime's name bounds the level a sandbox can be measured at, so a minimum above it is refused before anything is made.
        var configured = ContainerRuntimeSelector.LevelOf(_options.Runtime);
        if (!configured.Satisfies(spec.MinimumIsolation))
        {
            throw TooLow(spec, configured, "its runtime");
        }

        // The session's sandbox, when it is kept and still fits the spec; else it ends, and a new one is made.
        var key = new SessionKey(spec.Tenant, spec.Session, language.Name);
        _ = ReapAsync();
        if (_sessions.TryGetValue(key, out var kept))
        {
            if (kept.TryLease(spec, _time.GetUtcNow(), out var first))
            {
                return new ContainerSandboxLease(this, kept, first);
            }

            await EndAsync(key, kept).ConfigureAwait(false);
        }

        ContainerSandbox sandbox;
        using (await AdmitAsync(spec).ConfigureAwait(false))
        {
            sandbox = await CreateAsync(spec, language, fromPool: _options.WarmPool > 0 && spec.Network.IsClosed, ct).ConfigureAwait(false);
        }

        if (!sandbox.Isolation.Satisfies(spec.MinimumIsolation))
        {
            await sandbox.DisposeAsync().ConfigureAwait(false);
            throw TooLow(spec, sandbox.Isolation, "the measured level of its sandbox");
        }

        sandbox.LeaseFirst(_time.GetUtcNow());
        if (!_sessions.TryAdd(key, sandbox))
        {
            // Another acquisition of the session made one at the same time: this one serves this lease alone, and is removed when it is given back.
            sandbox.End();
        }

        return new ContainerSandboxLease(this, sandbox, isNew: true);
    }

    /// <summary>Ends a session (design 10, section 3): its sandboxes, one for each language, are removed with their files, at once or, while one
    /// is leased, when it is given back.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="session">The session.</param>
    /// <param name="ct">Not used: the session is ended all the same.</param>
    /// <returns>Whether the provider kept a sandbox for the session.</returns>
    public async ValueTask<bool> EndSessionAsync(TenantId tenant, SessionId session, CancellationToken ct)
    {
        var found = false;
        foreach (var (key, sandbox) in _sessions.Where(s => s.Key.Tenant == tenant && s.Key.Session == session).ToList())
        {
            found |= await EndAsync(key, sandbox).ConfigureAwait(false);
        }

        return found;
    }

    /// <summary>Removes the sandboxes whose sessions have gone unused for their idle limit, or are near their expiry (design 10, section 3), and,
    /// when it watches, ends the session of every sandbox whose work folder reached its size (<see cref="ContainerSandbox.WatchDiskAsync"/>;
    /// WP-9.4, R-12). The provider's timer calls it with the watch, and every acquisition without it, neither waiting for a reap under way.</summary>
    /// <param name="wait">Whether to wait for a reap under way, then reap again; otherwise a reap under way is left to finish alone.</param>
    /// <param name="watch">Whether to measure the work folder of every sandbox the provider holds.</param>
    /// <returns>How many sandboxes this call removed or ended.</returns>
    internal async Task<int> ReapAsync(bool wait = false, bool watch = false)
    {
        try
        {
            if (Volatile.Read(ref _disposed) == 1 || !await _reaping.WaitAsync(wait ? Timeout.Infinite : 0).ConfigureAwait(false))
            {
                return 0;
            }
        }
        catch (ObjectDisposedException)
        {
            return 0;
        }

        try
        {
            var now = _time.GetUtcNow();
            var removed = 0;
            foreach (var (key, sandbox) in _sessions.Where(s => s.Value.Reapable(now)).ToList())
            {
                if (_sessions.TryRemove(new KeyValuePair<SessionKey, ContainerSandbox>(key, sandbox)) && sandbox.End())
                {
                    await sandbox.DisposeAsync().ConfigureAwait(false);
                    removed++;
                }
            }

            if (watch)
            {
                foreach (var sandbox in _live.Values.ToList())
                {
                    if (await sandbox.WatchDiskAsync(CancellationToken.None).ConfigureAwait(false))
                    {
                        await EndAsync(new SessionKey(sandbox.Spec.Tenant, sandbox.Spec.Session, sandbox.Language), sandbox).ConfigureAwait(false);
                        removed++;
                    }
                }
            }

            return removed;
        }
        catch (Exception failure) when (failure is ObjectDisposedException || IsEngineFailure(failure))
        {
            // The provider was disposed of, or the engine failed: the next reap, or the sweep by the expiry, removes what is left.
            return 0;
        }
        finally
        {
            try
            {
                _reaping.Release();
            }
            catch (ObjectDisposedException)
            {
                // The provider was disposed of while it reaped.
            }
        }
    }

    /// <summary>Takes back a lease: the sandbox stays for its session, or is removed when its session has ended.</summary>
    internal async ValueTask ReleaseAsync(ContainerSandbox sandbox)
    {
        if (sandbox.Release(_time.GetUtcNow()))
        {
            await sandbox.DisposeAsync().ConfigureAwait(false);
        }
    }

    // Ends one kept sandbox: no new lease, and removed now or when its last lease is given back. One that is not kept for its session (one that
    // served a lease alone) is ended all the same.
    private async Task<bool> EndAsync(SessionKey key, ContainerSandbox sandbox)
    {
        if (!_sessions.TryRemove(new KeyValuePair<SessionKey, ContainerSandbox>(key, sandbox)))
        {
            if (sandbox.End())
            {
                await sandbox.DisposeAsync().ConfigureAwait(false);
            }

            return false;
        }

        if (sandbox.End())
        {
            await sandbox.DisposeAsync().ConfigureAwait(false);
        }

        return true;
    }

    /// <summary>The room for one more sandbox (design 10, section 3; WP-9.4, R-13), within <see cref="ContainerSandboxOptions.MaxSandboxesPerTenant"/>
    /// for the spec's tenant and <see cref="ContainerSandboxOptions.MaxSandboxes"/> for the provider: when either is full, the session unused the
    /// longest gives way, the tenant's own for the tenant's room, anyone's for the provider's, each tenant being held to its own room already;
    /// when every sandbox of that room is in use, the acquisition is refused as busy before anything is made. The room is held until the
    /// sandbox is made, or its making fails.</summary>
    private async Task<IDisposable> AdmitAsync(SandboxSpec spec)
    {
        while (true)
        {
            ContainerSandbox? victim;
            lock (_capacity)
            {
                var held = _live.Values.ToList();
                var tenant = held.Count(s => s.Spec.Tenant == spec.Tenant) + _reserved.GetValueOrDefault(spec.Tenant);
                var total = held.Count + _reservedTotal;
                var tenantFull = tenant >= _options.MaxSandboxesPerTenant;
                if (!tenantFull && total < _options.MaxSandboxes)
                {
                    _reserved[spec.Tenant] = _reserved.GetValueOrDefault(spec.Tenant) + 1;
                    _reservedTotal++;
                    return new Room(this, spec.Tenant);
                }

                victim = _sessions.Values.Where(s => !tenantFull || s.Spec.Tenant == spec.Tenant).OrderBy(s => s.LastUsed).FirstOrDefault(s => s.TryEvict());
                if (victim is null)
                {
                    var (setting, most, whose) = tenantFull
                        ? (nameof(ContainerSandboxOptions.MaxSandboxesPerTenant), _options.MaxSandboxesPerTenant, $"for the tenant '{spec.Tenant}'")
                        : (nameof(ContainerSandboxOptions.MaxSandboxes), _options.MaxSandboxes, "in all");
                    throw new ThrottledPortException($"The container provider holds its most sandboxes {whose} ({ContainerSandboxOptions.SectionName}:{setting} = {most}), "
                        + "every one in use; nothing was made and nothing ran. Try again when one is given back.", RetryAfter);
                }

                foreach (var kept in _sessions.Where(s => ReferenceEquals(s.Value, victim)).ToList())
                {
                    _sessions.TryRemove(kept);
                }
            }

            // The session unused the longest is removed with its files, as at its idle limit; its next acquisition gets a new sandbox.
            await victim.DisposeAsync().ConfigureAwait(false);
        }
    }

    private void Free(TenantId tenant)
    {
        lock (_capacity)
        {
            _reservedTotal--;
            if (_reserved.TryGetValue(tenant, out var count) && count > 1)
            {
                _reserved[tenant] = count - 1;
            }
            else
            {
                _reserved.Remove(tenant);
            }
        }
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
        var held = _live.Keys.Concat(_live.Values.Select(s => s.Egress?.ProxyId).OfType<string>()).Concat(_pool.Values.SelectMany(q => q.Select(p => p.Id)))
            .ToHashSet(StringComparer.Ordinal);
        var heldNetworks = _live.Values.Select(s => s.Egress?.Network).OfType<string>().ToHashSet(StringComparer.Ordinal);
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

            var networks = await Client.Networks.ListNetworksAsync(new NetworksListParameters { Filters = filter }, ct).ConfigureAwait(false);
            foreach (var network in networks.Where(n => !heldNetworks.Contains(n.Name) && Expired(n.Labels, now)))
            {
                await RemoveNetworkAsync(network.Name).ConfigureAwait(false);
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

    /// <summary>Removes every sandbox and pooled container of the provider, with their networks and proxies, then closes its connection to the engine.</summary>
    /// <returns>A task that completes when they are removed.</returns>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        await _reaper.DisposeAsync().ConfigureAwait(false);
        _sessions.Clear();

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
        await _reaping.WaitAsync().ConfigureAwait(false);
        _reaping.Dispose();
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

    /// <summary>Runs a short command in a running container, as the programs' unprivileged user in the work folder unless told otherwise, and
    /// returns its exit code and output.</summary>
    internal async Task<(long ExitCode, string Output)> RunAsync(string container, IReadOnlyList<string> command, CancellationToken ct,
        int user = ContainerHardening.Nobody, string workingDirectory = ContainerLanguage.WorkFolder)
    {
        var exec = await Client.Exec.CreateContainerExecAsync(container, new ContainerExecCreateParameters
        {
            Cmd = [.. command],
            User = $"{user}:{user}",
            WorkingDir = workingDirectory,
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

            // The engine's own pace, not a limit: real time, which a test's clock does not hold back.
            await Task.Delay(TimeSpan.FromMilliseconds(50), TimeProvider.System, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Writes an archive into a sandbox's volume, with the owners and modes its entries name: the engine's <c>CopyUIDGID</c> would give
    /// every entry to the container's user instead.</summary>
    internal Task ExtractAsync(string container, string path, Stream archive, CancellationToken ct) =>
        Client.Containers.ExtractArchiveToContainerAsync(container, new CopyToContainerParameters { Path = path, CopyUIDGID = false }, archive, ct);

    /// <summary>Removes a sandbox's proxy and its internal network.</summary>
    internal async Task RemoveEgressAsync(SandboxEgress egress)
    {
        await RemoveAsync(egress.ProxyId, null).ConfigureAwait(false);
        await RemoveNetworkAsync(egress.Network).ConfigureAwait(false);
    }

    // The network of a sandbox with a list (design 10, section 5): its internal network, with no address of the engine's host on it, and its
    // proxy, on that network and the provider's egress network, with the routes resolved here and checked by the outbound guard's rule.
    private async Task<SandboxEgress> StartEgressAsync(SandboxSpec spec, CancellationToken ct)
    {
        var denied = await ContainerEgress.DeniedAsync(DeploymentEndpoints(), _resolve, ct).ConfigureAwait(false);
        var routes = await ContainerEgress.RoutesAsync(spec.Network, _addressRule, denied, _resolve, ct).ConfigureAwait(false);
        await EnsureEgressNetworkAsync(ct).ConfigureAwait(false);
        var now = _time.GetUtcNow();
        var labels = new Dictionary<string, string>
        {
            [ContainerHardening.Label] = "1",
            [ContainerHardening.ExpiresLabel] = now.Add(_options.MaxAge).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture),
            [ContainerHardening.TenantLabel] = spec.Tenant.ToString(),
            [ContainerHardening.SessionLabel] = spec.Session.ToString(),
        };
        var network = $"prism-agents-sandbox-net-{Guid.CreateVersion7(now):N}";
        await Client.Networks.CreateNetworkAsync(new NetworksCreateParameters
        {
            Name = network,
            Driver = "bridge",
            Internal = true,
            Attachable = false,
            EnableIPv6 = false,
            Labels = new Dictionary<string, string>(labels),
            Options = new Dictionary<string, string> { ["com.docker.network.bridge.inhibit_ipv4"] = "true", ["com.docker.network.bridge.enable_ip_masquerade"] = "false" },
        }, ct).ConfigureAwait(false);
        string? proxy = null;
        try
        {
            var inspected = await Client.Networks.InspectNetworkAsync(network, ct).ConfigureAwait(false);
            var subnet = inspected.IPAM?.Config?.FirstOrDefault(c => !string.IsNullOrEmpty(c.Subnet))?.Subnet
                ?? throw new TransientPortException($"The container engine gave the sandbox network '{network}' no subnet.");
            labels[ContainerEgress.NetworkLabel] = network;
            var created = await Client.Containers.CreateContainerAsync(
                ContainerEgress.ProxyParameters(_options.PythonImage, ContainerEgress.RoutesJson(routes), subnet, labels, _options.SeccompProfile, _egressName), ct).ConfigureAwait(false);
            proxy = created.ID;
            await Client.Networks.ConnectNetworkAsync(network, new NetworkConnectParameters { Container = proxy }, ct).ConfigureAwait(false);
            await Client.Containers.StartContainerAsync(proxy, new ContainerStartParameters(), ct).ConfigureAwait(false);
            var started = await Client.Containers.InspectContainerAsync(proxy, ct).ConfigureAwait(false);
            var address = started.NetworkSettings?.Networks is { } attached && attached.TryGetValue(network, out var endpoint) && !string.IsNullOrEmpty(endpoint.IPAddress)
                ? endpoint.IPAddress
                : throw new TransientPortException($"The sandbox's proxy has no address on its network '{network}'.");
            await AwaitProxyAsync(proxy, ct).ConfigureAwait(false);
            return new SandboxEgress(network, proxy, address);
        }
        catch
        {
            if (proxy is not null)
            {
                await RemoveAsync(proxy, null).ConfigureAwait(false);
            }

            await RemoveNetworkAsync(network).ConfigureAwait(false);
            throw;
        }
    }

    // Waits until the proxy listens, so that a program's first connection is not refused.
    private async Task AwaitProxyAsync(string proxy, CancellationToken ct)
    {
        IReadOnlyList<string> probe = ["python", "-I", "-c", $"import socket; socket.create_connection(('127.0.0.1', {ContainerEgress.ProxyPort}), 1).close()"];
        for (var attempt = 0; attempt < 50; attempt++)
        {
            if ((await RunAsync(proxy, probe, ct, ContainerHardening.Keeper, "/").ConfigureAwait(false)).ExitCode == 0)
            {
                return;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(100), TimeProvider.System, ct).ConfigureAwait(false);
        }

        throw new TransientPortException("The sandbox's egress proxy did not start.");
    }

    // The provider's egress network, made once, shared by the proxies; its containers cannot reach each other, and no sweep removes it.
    private Task EnsureEgressNetworkAsync(CancellationToken ct)
    {
        lock (_infoLock)
        {
            if (_egressNetwork is null || _egressNetwork.IsFaulted || _egressNetwork.IsCanceled)
            {
                _egressNetwork = MakeAsync(ct);
            }

            return _egressNetwork;
        }

        async Task MakeAsync(CancellationToken token)
        {
            try
            {
                await Client.Networks.InspectNetworkAsync(_egressName, token).ConfigureAwait(false);
                return;
            }
            catch (DockerApiException failure) when (failure.StatusCode == HttpStatusCode.NotFound)
            {
            }

            try
            {
                await Client.Networks.CreateNetworkAsync(new NetworksCreateParameters
                {
                    Name = _egressName,
                    Driver = "bridge",
                    Labels = new Dictionary<string, string> { [ContainerEgress.EgressLabel] = "1" },
                    Options = new Dictionary<string, string> { ["com.docker.network.bridge.enable_icc"] = "false" },
                }, token).ConfigureAwait(false);
            }
            catch (DockerApiException failure) when (failure.StatusCode == HttpStatusCode.Conflict)
            {
                // Another provider made it first.
            }
        }
    }

    // The deployment's own endpoints, which no proxy reaches whatever a list says: the engine's, and those the settings name.
    private IEnumerable<string> DeploymentEndpoints() =>
        _options.Endpoint is { Scheme: "tcp" or "http" or "https" or "ssh" } engine ? [engine.ToString(), .. _options.DeploymentEndpoints] : _options.DeploymentEndpoints;

    private async Task RemoveNetworkAsync(string network)
    {
        try
        {
            await Client.Networks.DeleteNetworkAsync(network, CancellationToken.None).ConfigureAwait(false);
        }
        catch (DockerApiException failure) when (failure.StatusCode is HttpStatusCode.NotFound or HttpStatusCode.Conflict or HttpStatusCode.Forbidden)
        {
            // Already gone, or still being released by its containers: the sweep removes it by its expiry.
        }
        catch (Exception failure) when (IsEngineFailure(failure))
        {
            // The engine is gone; the sweep removes it by its expiry.
        }
    }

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
        SandboxEgress? egress = null;
        try
        {
            await CheckRuntimeAsync(ct).ConfigureAwait(false);
            if (!spec.Network.IsClosed)
            {
                egress = await StartEgressAsync(spec, ct).ConfigureAwait(false);
            }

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
                prepared = await PrepareAsync(key, language, spec, egress, ct).ConfigureAwait(false);
                await Client.Containers.StartContainerAsync(prepared.Id, new ContainerStartParameters(), ct).ConfigureAwait(false);
            }

            var isolation = await MeasureAsync(prepared.Id, language, ct).ConfigureAwait(false);
            var sandbox = new ContainerSandbox(this, prepared.Id, prepared.Volume, spec, language, key.Image, isolation, prepared.Made.Add(_options.MaxAge), egress);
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

            if (egress is not null)
            {
                await RemoveEgressAsync(egress).ConfigureAwait(false);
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
    private async Task<Prepared> PrepareAsync(PoolKey key, ContainerLanguage language, SandboxSpec? owner, SandboxEgress? egress, CancellationToken ct)
    {
        var now = _time.GetUtcNow();
        var expires = now.Add(_options.MaxAge).ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        var volume = $"prism-agents-sandbox-{Guid.CreateVersion7(now):N}";
        var labels = new Dictionary<string, string> { [ContainerHardening.Label] = "1", [ContainerHardening.ExpiresLabel] = expires };
        await Client.Volumes.CreateAsync(VolumeParameters(volume, labels, key.Limits, _options.SizedWorkVolume), ct).ConfigureAwait(false);
        labels[ContainerHardening.VolumeLabel] = volume;
        if (owner is not null)
        {
            labels[ContainerHardening.TenantLabel] = owner.Tenant.ToString();
            labels[ContainerHardening.SessionLabel] = owner.Session.ToString();
        }

        if (egress is not null)
        {
            labels[ContainerEgress.NetworkLabel] = egress.Network;
            labels[ContainerEgress.ProxyLabel] = egress.ProxyId;
        }

        var parameters = ContainerHardening.Parameters(key.Image, language, key.Limits, key.Runtime, volume, labels, _options.SeccompProfile, egress);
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

    /// <summary>The parameters of a sandbox's volume: labelled with its expiry, and, with <see cref="ContainerSandboxOptions.SizedWorkVolume"/>, made
    /// with the size of the work folder by the local driver's <c>size</c> option (design 10, section 4; WP-9.4, R-12).</summary>
    internal static VolumesCreateParameters VolumeParameters(string name, IDictionary<string, string> labels, SandboxLimits limits, bool sized)
    {
        var parameters = new VolumesCreateParameters { Name = name, Labels = new Dictionary<string, string>(labels) };
        if (sized)
        {
            parameters.DriverOpts = new Dictionary<string, string> { ["size"] = limits.WorkDiskBytes.ToString(CultureInfo.InvariantCulture) };
        }

        return parameters;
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
                queue.Enqueue(await PrepareAsync(key, language, owner: null, egress: null, CancellationToken.None).ConfigureAwait(false));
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

    // What a session's sandbox is kept by: its tenant, its session and its language, which names its image (design 10, section 3).
    private sealed record SessionKey(TenantId Tenant, SessionId Session, string Language);

    private sealed record Prepared(string Id, string Volume, DateTimeOffset Made);

    // The room an acquisition holds until its sandbox is made, or its making fails.
    private sealed class Room(ContainerSandboxProvider provider, TenantId tenant) : IDisposable
    {
        private int _freed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _freed, 1) == 0)
            {
                provider.Free(tenant);
            }
        }
    }
}
