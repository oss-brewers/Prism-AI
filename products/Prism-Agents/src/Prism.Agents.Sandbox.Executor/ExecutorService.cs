using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Sandbox.Executor;

/// <summary>The executor (design 10, section 9; SBX-17): serves the remote sandbox protocol 1.1 by running each request through the sandbox
/// provider of its own machine, the container provider. It holds no tenant data beyond a session's life and no credential of the runtime: a
/// session is keyed by the authenticated caller and the session id, which the client derived from the tenant and the session by a hash, and the
/// caller's name is the tenant the provider keeps the sandbox for, so that no caller reaches another's. Sandboxes in use are bounded, with a
/// queue fair between callers; a request that cannot have one is told "busy" before anything is created. A session that goes unused for its
/// idle limit is ended with its files; a sandbox of one execution is ended with it, also when its client goes away.</summary>
internal sealed class ExecutorService(ISandboxProvider provider, IOptions<ExecutorOptions> options, FairGate gate, ExecutorMetrics metrics, TimeProvider time,
    ILogger<ExecutorService> logger) : IDisposable
{
    private readonly ConcurrentDictionary<(string Caller, string Id), ExecutorSession> _sessions = new();
    private readonly SemaphoreSlim _probing = new(1, 1);
    private SandboxIsolation? _level;
    private string? _imageDigest;

    private ExecutorOptions Options => options.Value;

    /// <summary>The most the executor grants.</summary>
    public SandboxLimits Most => SandboxLimits.FromOptions(Options.Limits);

    /// <summary>Whether sessions are kept: the provider keeps a sandbox for a session.</summary>
    public bool Sessions => provider.Descriptor.Capabilities.HasFlag(SandboxCapabilities.Sessions);

    /// <summary>Whether a network list can be enforced.</summary>
    public bool AllowList => Options.AllowNetwork && provider.Descriptor.Capabilities.HasFlag(SandboxCapabilities.NetworkAllowList);

    /// <summary>The sessions open now.</summary>
    public int OpenSessions => _sessions.Count;

    /// <summary>The level of the provider's sandboxes, as its probe established it; a probe that fails is not kept.</summary>
    public async ValueTask<SandboxIsolation> LevelAsync(CancellationToken ct)
    {
        if (_level is { } known)
        {
            return known;
        }

        await _probing.WaitAsync(ct);
        try
        {
            _level ??= await provider.ProbeIsolationAsync(ct);
            return _level.Value;
        }
        catch (PortException exception)
        {
            throw new ExecutorRefusal(HttpStatusCode.ServiceUnavailable, "unavailable", $"The executor cannot establish its isolation level: {exception.Message}");
        }
        finally
        {
            _probing.Release();
        }
    }

    public IReadOnlyList<string> Languages => provider.Descriptor.Languages;

    public async ValueTask<WireCapabilities> CapabilitiesAsync(CancellationToken ct) => new()
    {
        ProtocolVersion = ExecutorProtocol.Version,
        ProtocolVersions = ["1.0", ExecutorProtocol.Version],
        Isolation = ExecutorProtocol.NameOf(await LevelAsync(ct)),
        Languages = Languages,
        ImageDigest = _imageDigest,
        Sessions = Sessions,
        FileStreams = Sessions,
        Network = new WireNetworkCapability(AllowList),
        Limits = ExecutorProtocol.LimitsOf(Most),
        MaxIdleSeconds = (long)Options.MaxIdle.TotalSeconds,
    };

    public ValueTask<SandboxHealth> HealthAsync(CancellationToken ct) => provider.CheckHealthAsync(ct);

    /// <summary>Opens a session, or returns the sandbox kept for it, and says which (protocol, section 4.1).</summary>
    public async Task<WireOpenAnswer> OpenAsync(string caller, string id, WireOpen message, CancellationToken ct)
    {
        RequireSessions();
        CheckSessionId(id);
        var spec = await SpecAsync(caller, id, message, message.IdleSeconds, ct);
        var session = _sessions.GetOrAdd((caller, id), key => new ExecutorSession(key.Caller, key.Id, time.GetUtcNow()));
        await session.Lock.WaitAsync(ct);
        try
        {
            using var place = await EnterAsync(caller, ct);
            await using var sandbox = await AcquireAsync(spec, ct);
            session.Spec = spec;
            session.Touch(time.GetUtcNow());
            return new WireOpenAnswer(sandbox.IsNew, ExecutorProtocol.NameOf(sandbox.Isolation), Digest(sandbox), ExecutorProtocol.LimitsOf(spec.Limits), (long)spec.IdleLimit.TotalSeconds);
        }
        finally
        {
            session.Lock.Release();
        }
    }

    /// <summary>Runs one program (protocol, section 3.3).</summary>
    public async Task<WireExecuteAnswer> ExecuteAsync(string caller, WireExecute message, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(message.Code))
        {
            throw new ExecutorRefusal(HttpStatusCode.BadRequest, "invalid_request", "The request has no code.");
        }

        var named = message.Session?.Id is { Length: > 0 };
        if (named && !Sessions)
        {
            throw new ExecutorRefusal(HttpStatusCode.UnprocessableEntity, "control_unavailable", "The executor keeps no sessions.", "sessions");
        }

        var id = named ? message.Session!.Id! : "x" + Guid.NewGuid().ToString("N");
        CheckSessionId(id);
        var spec = await SpecAsync(caller, id, message, message.Session?.IdleSeconds, ct);
        var files = InlineFiles(message.Files, spec.Limits);
        var session = named ? _sessions.GetOrAdd((caller, id), key => new ExecutorSession(key.Caller, key.Id, time.GetUtcNow())) : new ExecutorSession(caller, id, time.GetUtcNow());
        await session.Lock.WaitAsync(ct);
        try
        {
            using var place = await EnterAsync(caller, ct);
            var ran = false;
            try
            {
                await using var sandbox = await AcquireAsync(spec, ct);
                session.Spec = spec;
                foreach (var (name, content) in files)
                {
                    using var stream = new MemoryStream(content, writable: false);
                    await sandbox.CopyInAsync(name, stream, content.Length, ct);
                }

                ran = true;
                var request = new SandboxRequest(spec.Language, message.Code)
                {
                    Inputs = message.Inputs ?? [],
                    TimeLimit = spec.Limits.WallClock,
                };
                var execution = await sandbox.ExecuteAsync(request, ct);
                var listing = await sandbox.ListOutputAsync(ct);
                var inline = named ? null : await ReadOutputAsync(sandbox, listing, spec.Limits, ct);
                metrics.Executed(execution.TimedOut ? "timed_out" : execution.ExitCode == 0 ? "succeeded" : "failed");
                return new WireExecuteAnswer
                {
                    ExitCode = execution.ExitCode,
                    Stdout = execution.StandardOutput,
                    Stderr = execution.StandardError,
                    Result = execution.Result,
                    Files = inline,
                    DurationMs = execution.Duration.TotalMilliseconds,
                    TimedOut = execution.TimedOut,
                    Isolation = ExecutorProtocol.NameOf(sandbox.Isolation),
                    ImageDigest = Digest(sandbox),
                    LimitsApplied = ExecutorProtocol.LimitsOf(spec.Limits),
                    LimitsReached = execution.LimitsReached,
                    OutputTruncated = execution.OutputTruncated,
                    SessionReset = execution.SessionReset,
                    OutputFiles = [.. listing.Select(f => new WireFileInfo(f.Name, f.Length))],
                };
            }
            catch (Exception exception) when (exception is PortException or AgentException && !ct.IsCancellationRequested)
            {
                metrics.Executed("error");
                throw Map(exception, ran);
            }
        }
        finally
        {
            session.Touch(time.GetUtcNow());
            session.Lock.Release();
            if (!named)
            {
                // A sandbox of one execution goes with it, also when its client went away.
                await EndProviderSessionAsync(caller, id);
            }
        }
    }

    /// <summary>Places a file in a session's work folder (protocol, section 5).</summary>
    public async Task PutFileAsync(string caller, string id, string name, Stream body, long? length, CancellationToken ct)
    {
        var session = Open(caller, id);
        CheckPath(name);
        var limits = session.Spec!.Limits;
        if (length is null)
        {
            throw new ExecutorRefusal(HttpStatusCode.BadRequest, "invalid_request", "A file is sent with its Content-Length.");
        }

        if (length > limits.FileBytes)
        {
            throw new ExecutorRefusal(HttpStatusCode.RequestEntityTooLarge, "limit_exceeded", $"The file has {length} bytes, above the limit of {limits.FileBytes}.", "limits.fileBytes");
        }

        await WithSandboxAsync(session, async sandbox =>
        {
            await sandbox.CopyInAsync(name, body, length.Value, ct);
            return true;
        }, ct);
    }

    /// <summary>Lists a session's work folder.</summary>
    public async Task<WireFileList> ListFilesAsync(string caller, string id, CancellationToken ct)
    {
        var session = Open(caller, id);
        var listing = await WithSandboxAsync(session, async sandbox => await sandbox.ListOutputAsync(ct), ct);
        return new WireFileList([.. listing.Select(f => new WireFileInfo(f.Name, f.Length))]);
    }

    /// <summary>Reads a file of a session's work folder, into memory within the file limit.</summary>
    public async Task<byte[]> GetFileAsync(string caller, string id, string name, CancellationToken ct)
    {
        var session = Open(caller, id);
        CheckPath(name);
        return await WithSandboxAsync(session, async sandbox =>
        {
            var listing = await sandbox.ListOutputAsync(ct);
            if (!listing.Any(f => string.Equals(f.Name, name, StringComparison.Ordinal)))
            {
                throw new ExecutorRefusal(HttpStatusCode.NotFound, "file_not_found", "The session has no such file.");
            }

            var content = await sandbox.CopyOutAsync(name, ct);
            await using (content)
            {
                using var copy = new MemoryStream();
                await content.CopyToAsync(copy, ct);
                return copy.ToArray();
            }
        }, ct);
    }

    /// <summary>Ends a session (protocol, section 4.2): the provider destroys its sandbox with its files.</summary>
    public async Task<bool> EndAsync(string caller, string id, CancellationToken ct)
    {
        CheckSessionId(id);
        var known = _sessions.TryRemove((caller, id), out _);
        var ended = await EndProviderSessionAsync(caller, id);
        return known || ended;
    }

    /// <summary>Ends every session that has gone unused for its idle limit: its client has gone away.</summary>
    /// <param name="ct">Cancels the sweep.</param>
    /// <returns>How many sessions were ended.</returns>
    public async Task<int> SweepAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var ended = 0;
        foreach (var (key, session) in _sessions)
        {
            ct.ThrowIfCancellationRequested();
            var idle = session.Spec?.IdleLimit ?? Options.DefaultIdle;
            if (now - session.LastUsed < idle || !session.Lock.Wait(0, CancellationToken.None))
            {
                continue;
            }

            try
            {
                if (_sessions.TryRemove(new KeyValuePair<(string, string), ExecutorSession>(key, session)))
                {
                    await EndProviderSessionAsync(key.Caller, key.Id);
                    ended++;
                }
            }
            finally
            {
                session.Lock.Release();
            }
        }

        return ended;
    }

    /// <inheritdoc />
    public void Dispose() => _probing.Dispose();

    private ExecutorSession Open(string caller, string id)
    {
        RequireSessions();
        CheckSessionId(id);
        return _sessions.TryGetValue((caller, id), out var session) && session.Spec is not null
            ? session
            : throw new ExecutorRefusal(HttpStatusCode.NotFound, "session_unknown", "The session is not open.");
    }

    private async Task<T> WithSandboxAsync<T>(ExecutorSession session, Func<ISandbox, Task<T>> act, CancellationToken ct)
    {
        await session.Lock.WaitAsync(ct);
        try
        {
            await using var sandbox = await AcquireAsync(session.Spec!, ct);
            session.Touch(time.GetUtcNow());
            return await act(sandbox);
        }
        catch (Exception exception) when (exception is PortException or AgentException && !ct.IsCancellationRequested)
        {
            throw Map(exception, ran: false);
        }
        finally
        {
            session.Lock.Release();
        }
    }

    private async Task<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct)
    {
        var sandbox = await provider.AcquireAsync(spec, ct);
        if (!sandbox.Isolation.Satisfies(spec.MinimumIsolation))
        {
            await sandbox.DisposeAsync();
            throw new ExecutorRefusal(HttpStatusCode.UnprocessableEntity, "control_unavailable",
                $"The sandbox was established at {ExecutorProtocol.NameOf(sandbox.Isolation)}, below the minimum asked for.", "isolation");
        }

        return sandbox;
    }

    private async Task<IDisposable> EnterAsync(string caller, CancellationToken ct)
    {
        var started = time.GetTimestamp();
        var place = await gate.EnterAsync(caller, ct);
        metrics.Waited(time.GetElapsedTime(started));
        if (place is null)
        {
            metrics.Executed("busy");
            throw new ExecutorRefusal(HttpStatusCode.TooManyRequests, "busy", "The executor is at its limit of sandboxes in use; nothing ran.", retryAfter: Options.RetryAfter);
        }

        metrics.Acquired();
        return new Counted(place, metrics);
    }

    private async Task<bool> EndProviderSessionAsync(string caller, string id)
    {
        try
        {
            return await provider.EndSessionAsync(new TenantId(caller), new SessionId(id), CancellationToken.None);
        }
        catch (Exception exception) when (exception is PortException or AgentException)
        {
            logger.LogWarning("A session of the caller {Caller} could not be ended now; the provider's sweep removes it by its expiry: {Reason}", caller, exception.Message);
            return false;
        }
    }

    // What a request asks for, checked against what the executor grants: each limit within the most, the network only where a list can be
    // enforced, the level no higher than the provider's; an absent limit is the most.
    private async Task<SandboxSpec> SpecAsync(string caller, string id, IWireSpec message, long? idleSeconds, CancellationToken ct)
    {
        if (message.Language is not { Length: > 0 } language)
        {
            throw new ExecutorRefusal(HttpStatusCode.BadRequest, "invalid_request", "The request names no language.");
        }

        if (!provider.Descriptor.Runs(language))
        {
            throw new ExecutorRefusal(HttpStatusCode.BadRequest, "language_unsupported", $"The executor runs {string.Join(" and ", Languages)}, not '{language}'.");
        }

        var most = Most;
        var asked = message.Limits ?? new WireLimits();
        var limits = new SandboxLimits
        {
            WallClock = Time(message.TimeoutMs ?? asked.TimeoutMs, most.WallClock, "timeoutMs"),
            MemoryBytes = Size(message.MemoryBytes ?? asked.MemoryBytes, most.MemoryBytes, "memoryBytes"),
            Processors = asked.CpuCount is { } cpu ? (cpu > 0 && cpu <= most.Processors ? cpu : throw Above("limits.cpuCount", cpu, most.Processors)) : most.Processors,
            CpuTime = Time(asked.CpuTimeMs, most.CpuTime, "limits.cpuTimeMs"),
            Processes = (int)Size(asked.Processes, most.Processes, "limits.processes"),
            WorkDiskBytes = Size(asked.DiskBytes, most.WorkDiskBytes, "limits.diskBytes"),
            TempDiskBytes = Size(asked.TempDiskBytes, most.TempDiskBytes, "limits.tempDiskBytes"),
            OutputBytes = Size(asked.OutputBytes, most.OutputBytes, "limits.outputBytes"),
            FileBytes = Size(asked.FileBytes, most.FileBytes, "limits.fileBytes"),
            ExecutionFileBytes = Size(asked.ExecutionFileBytes, most.ExecutionFileBytes, "limits.executionFileBytes"),
            ExecutionFiles = (int)Size(asked.ExecutionFiles, most.ExecutionFiles, "limits.executionFiles"),
        };

        var network = SandboxNetwork.None;
        if (message.Network is { } wire ? wire.Mode == "allowList" : message.AllowNetwork == true)
        {
            if (!AllowList)
            {
                throw new ExecutorRefusal(HttpStatusCode.UnprocessableEntity, "control_unavailable", "The executor does not enforce a network list.", "network.allowList");
            }

            var destinations = new List<SandboxDestination>();
            foreach (var text in message.Network?.Destinations ?? [])
            {
                destinations.Add(SandboxDestination.TryParse(text, out var destination)
                    ? destination
                    : throw new ExecutorRefusal(HttpStatusCode.BadRequest, "invalid_request", $"'{text}' is not a destination (host:port)."));
            }

            network = new SandboxNetwork { Destinations = destinations };
        }
        else if (message.Network is { Mode: not (null or "none") } other)
        {
            throw new ExecutorRefusal(HttpStatusCode.BadRequest, "invalid_request", $"'{other.Mode}' is not a network mode.");
        }

        var level = await LevelAsync(ct);
        var minimum = ExecutorProtocol.LevelOf(message.MinimumIsolation) ?? SandboxIsolation.SharedKernel;
        if (!level.Satisfies(minimum))
        {
            throw new ExecutorRefusal(HttpStatusCode.UnprocessableEntity, "control_unavailable",
                $"The executor gives {ExecutorProtocol.NameOf(level)}, below the {ExecutorProtocol.NameOf(minimum)} asked for.", "isolation");
        }

        var idle = idleSeconds is { } seconds and > 0 ? TimeSpan.FromSeconds(seconds) : Options.DefaultIdle;
        idle = idle > Options.MaxIdle ? Options.MaxIdle : idle;
        return new SandboxSpec(new TenantId(caller), new SessionId(id), language.ToLowerInvariant(), minimum, limits, network, idle);
    }

    private static List<(string Name, byte[] Content)> InlineFiles(IReadOnlyList<WireFile>? files, SandboxLimits limits)
    {
        var decoded = new List<(string Name, byte[] Content)>();
        long total = 0;
        foreach (var file in files ?? [])
        {
            if (file.Name is not { Length: > 0 } name || file.Content is null)
            {
                throw new ExecutorRefusal(HttpStatusCode.BadRequest, "invalid_request", "A file has no name or no content.");
            }

            CheckPath(name);
            byte[] content;
            try
            {
                content = Convert.FromBase64String(file.Content);
            }
            catch (FormatException)
            {
                throw new ExecutorRefusal(HttpStatusCode.BadRequest, "invalid_request", $"The content of '{name}' is not base64.");
            }

            total += content.Length;
            if (content.Length > limits.FileBytes)
            {
                throw new ExecutorRefusal(HttpStatusCode.RequestEntityTooLarge, "limit_exceeded", $"The file '{name}' is above the limit of {limits.FileBytes} bytes.", "limits.fileBytes");
            }

            if (decoded.Count + 1 > limits.ExecutionFiles || total > limits.ExecutionFileBytes)
            {
                throw new ExecutorRefusal(HttpStatusCode.RequestEntityTooLarge, "limit_exceeded", "The files of the request are above the limits of one execution.", "limits.executionFileBytes");
            }

            decoded.Add((name, content));
        }

        return decoded;
    }

    private static async Task<IReadOnlyList<WireFile>> ReadOutputAsync(ISandbox sandbox, IReadOnlyList<SandboxFileInfo> listing, SandboxLimits limits, CancellationToken ct)
    {
        var files = new List<WireFile>();
        long total = 0;
        foreach (var file in listing.OrderBy(f => f.Name, StringComparer.Ordinal))
        {
            if (file.Length > limits.FileBytes || files.Count + 1 > limits.ExecutionFiles || total + file.Length > limits.ExecutionFileBytes)
            {
                continue;
            }

            var content = await sandbox.CopyOutAsync(file.Name, ct);
            await using (content)
            {
                using var copy = new MemoryStream();
                await content.CopyToAsync(copy, ct);
                total += copy.Length;
                files.Add(new WireFile(file.Name, Convert.ToBase64String(copy.GetBuffer(), 0, (int)copy.Length)));
            }
        }

        return files;
    }

    private string? Digest(ISandbox sandbox)
    {
        if (sandbox.ImageDigest is { Length: > 0 } digest)
        {
            _imageDigest = digest;
            return digest;
        }

        return null;
    }

    private void RequireSessions()
    {
        if (!Sessions)
        {
            throw new ExecutorRefusal(HttpStatusCode.UnprocessableEntity, "control_unavailable", "The executor keeps no sessions.", "sessions");
        }
    }

    private static ExecutorRefusal Map(Exception exception, bool ran) => exception switch
    {
        ExecutorRefusal refusal => refusal,
        AgentException { Error.Code: AgentErrorCodes.SandboxIsolationTooLow } => new(HttpStatusCode.UnprocessableEntity, "control_unavailable", exception.Message, "isolation"),
        CapabilityNotSupportedException capability => new(HttpStatusCode.UnprocessableEntity, "control_unavailable", exception.Message, capability.Capability),

        // The provider holds its most sandboxes for the caller or in all, every one in use (WP-9.4, R-13): busy, as at the gate, before anything ran.
        ThrottledPortException throttled when !ran => new(HttpStatusCode.TooManyRequests, "busy", throttled.Message, retryAfter: throttled.RetryAfter ?? TimeSpan.FromSeconds(2)),
        _ when ran => new(HttpStatusCode.InternalServerError, "failed", "The executor failed during the execution; the program may have run."),
        PortException { Retryable: true } => new(HttpStatusCode.ServiceUnavailable, "unavailable", "The executor cannot reach its container engine; nothing ran."),
        _ => new(HttpStatusCode.BadRequest, "invalid_request", exception.Message),
    };

    private static void CheckSessionId(string id)
    {
        if (!SessionId.TryParse(id, out _))
        {
            throw new ExecutorRefusal(HttpStatusCode.BadRequest, "invalid_request", "A session id has from 1 to 64 letters, digits, hyphens and underscores.");
        }
    }

    private static void CheckPath(string name)
    {
        if (string.IsNullOrEmpty(name) || name[0] == '/' || name.Contains('\\', StringComparison.Ordinal) || name.Any(char.IsControl)
            || !name.Split('/').All(s => s.Length is > 0 and <= 255 && s is not ("." or "..")))
        {
            throw new ExecutorRefusal(HttpStatusCode.BadRequest, "invalid_request", "A file's name is a relative path of plain segments in the work folder.");
        }
    }

    private static TimeSpan Time(long? milliseconds, TimeSpan most, string control) =>
        milliseconds is { } ms ? ms > 0 && ms <= most.TotalMilliseconds ? TimeSpan.FromMilliseconds(ms) : throw Above(control, ms, most.TotalMilliseconds) : most;

    private static long Size(long? asked, long most, string control) =>
        asked is { } value ? value > 0 && value <= most ? value : throw Above(control, value, most) : most;

    private static ExecutorRefusal Above(string control, double asked, double most) => asked <= 0
        ? new(HttpStatusCode.BadRequest, "invalid_request", $"{control} is not positive.")
        : new(HttpStatusCode.UnprocessableEntity, "control_unavailable", $"The executor grants at most {most} for {control}; {asked} was asked for.", control);

    /// <summary>A place of the gate, counted in the metric of sandboxes in use.</summary>
    private sealed class Counted(IDisposable place, ExecutorMetrics metrics) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                place.Dispose();
                metrics.Released();
            }
        }
    }
}

/// <summary>A session of a caller: its spec, when it was last used, and the lock that runs its requests one at a time.</summary>
internal sealed class ExecutorSession(string caller, string id, DateTimeOffset created)
{
    public string Caller { get; } = caller;

    public string Id { get; } = id;

    public SemaphoreSlim Lock { get; } = new(1, 1);

    public SandboxSpec? Spec { get; set; }

    public DateTimeOffset LastUsed { get; private set; } = created;

    public void Touch(DateTimeOffset now) => LastUsed = now;
}
