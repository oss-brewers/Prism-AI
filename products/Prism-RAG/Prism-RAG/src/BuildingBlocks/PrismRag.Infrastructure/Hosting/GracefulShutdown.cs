using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace PrismRag.Infrastructure.Hosting;

/// <summary>
/// Brings a host down without losing work. When the host is asked to stop it first stops taking new work,
/// then waits for the work in flight for as long as the drain window allows, and then runs the release
/// hooks, which give back the leases and jobs that were not finished so that another host picks them up at once.
/// </summary>
public sealed partial class GracefulShutdown(TimeProvider timeProvider, ILogger<GracefulShutdown> logger) : IHostedLifecycleService
{
    /// <summary>The setting that holds the drain window in seconds.</summary>
    public const string DrainSetting = "Prism:Rag:Host:ShutdownDrainSeconds";

    private readonly Lock _gate = new();
    private readonly List<Func<CancellationToken, Task>> _releaseHooks = [];
    private readonly TaskCompletionSource _drained = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _inFlight;
    private bool _accepting = true;

    /// <summary>How long work in flight is waited for. Thirty seconds unless configured otherwise.</summary>
    public TimeSpan DrainWindow { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>False from the moment the host is asked to stop. A worker checks it before it leases a job.</summary>
    public bool IsAcceptingWork
    {
        get
        {
            lock (_gate)
            {
                return _accepting;
            }
        }
    }

    /// <summary>The number of pieces of work in flight.</summary>
    public int InFlight
    {
        get
        {
            lock (_gate)
            {
                return _inFlight;
            }
        }
    }

    /// <summary>Reads the drain window from configuration.</summary>
    /// <exception cref="HostConfigurationException">The setting is not a number of seconds from 0 to 3600.</exception>
    public GracefulShutdown Configure(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        if (configuration[DrainSetting] is { Length: > 0 } text)
        {
            DrainWindow = double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var seconds) && seconds is >= 0 and <= 3600
                ? TimeSpan.FromSeconds(seconds)
                : throw new HostConfigurationException($"The setting '{DrainSetting}' is '{text}'; it must be a number of seconds from 0 to 3600.") { Setting = DrainSetting };
        }

        return this;
    }

    /// <summary>
    /// Marks a piece of work as in flight until what is returned is disposed. Returns null when the host no
    /// longer takes work, and the caller then leaves the work for another host.
    /// </summary>
    public IDisposable? TryBeginWork()
    {
        lock (_gate)
        {
            if (!_accepting)
            {
                return null;
            }

            _inFlight++;
            return new WorkScope(this);
        }
    }

    /// <summary>Adds a hook that runs after the drain: release leases, abandon jobs that were not finished.</summary>
    public void OnRelease(Func<CancellationToken, Task> hook)
    {
        ArgumentNullException.ThrowIfNull(hook);
        lock (_gate)
        {
            _releaseHooks.Add(hook);
        }
    }

    /// <inheritdoc />
    public Task StartingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public async Task StoppingAsync(CancellationToken cancellationToken)
    {
        int waiting;
        Func<CancellationToken, Task>[] hooks;
        lock (_gate)
        {
            _accepting = false;
            waiting = _inFlight;
            if (waiting == 0)
            {
                _drained.TrySetResult();
            }
        }

        LogStopping(logger, waiting, DrainWindow.TotalSeconds);

        var drained = true;
        try
        {
            await _drained.Task.WaitAsync(DrainWindow, timeProvider, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            drained = false;
        }
        catch (OperationCanceledException)
        {
            drained = false;
        }

        lock (_gate)
        {
            hooks = [.. _releaseHooks];
            waiting = _inFlight;
        }

        if (!drained)
        {
            LogDrainWindowElapsed(logger, waiting);
        }

        // The hooks run whether or not the drain finished: what is still held must be given back either way.
        foreach (var hook in hooks)
        {
            await hook(CancellationToken.None).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    private void EndWork()
    {
        lock (_gate)
        {
            _inFlight--;
            if (_inFlight == 0 && !_accepting)
            {
                _drained.TrySetResult();
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "The host is stopping: no new work is taken; waiting up to {DrainSeconds} s for {InFlight} piece(s) of work in flight")]
    private static partial void LogStopping(ILogger logger, int inFlight, double drainSeconds);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The drain window ended with {InFlight} piece(s) of work still in flight; they are given back for another host")]
    private static partial void LogDrainWindowElapsed(ILogger logger, int inFlight);

    private sealed class WorkScope(GracefulShutdown owner) : IDisposable
    {
        private int _disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                owner.EndWork();
            }
        }
    }
}

/// <summary>What a host reports about itself at regular intervals.</summary>
/// <param name="HostId">The id of this process, unique among the hosts of a deployment.</param>
/// <param name="Kind">The kind of host.</param>
/// <param name="Roles">The roles it runs.</param>
/// <param name="Version">The version of the build.</param>
/// <param name="At">When the heartbeat was made.</param>
public sealed record HostHeartbeat(string HostId, HostKind Kind, IReadOnlyList<string> Roles, string Version, DateTimeOffset At);

/// <summary>Where heartbeats go. The relational store implements it with the <c>host_heartbeats</c> table in Phase 1.</summary>
public interface IHostHeartbeatWriter
{
    /// <summary>Records a heartbeat.</summary>
    Task WriteAsync(HostHeartbeat heartbeat, CancellationToken cancellationToken);
}

/// <summary>Records nothing. It stands in until the relational store arrives.</summary>
public sealed class NullHostHeartbeatWriter : IHostHeartbeatWriter
{
    /// <inheritdoc />
    public Task WriteAsync(HostHeartbeat heartbeat, CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Writes a heartbeat of this host at a regular interval, so that operators and the scheduler see which hosts are alive.</summary>
public sealed class HostHeartbeatService(IHostHeartbeatWriter writer, HostRoleOptions roles, TimeProvider timeProvider) : BackgroundService
{
    /// <summary>The time between two heartbeats.</summary>
    public TimeSpan Interval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>The id of this process: the machine name and the process id.</summary>
    public string HostId { get; } = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{Environment.MachineName}:{Environment.ProcessId}");

    /// <summary>The version of the build, from the informational version of the entry assembly.</summary>
    public static string BuildVersion { get; } = ReadVersion();

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(Interval, timeProvider);
        do
        {
            await writer.WriteAsync(new HostHeartbeat(HostId, roles.Kind, roles.RoleNames, BuildVersion, timeProvider.GetUtcNow()), stoppingToken).ConfigureAwait(false);
        }
        while (await WaitAsync(timer, stoppingToken).ConfigureAwait(false));
    }

    private static async Task<bool> WaitAsync(PeriodicTimer timer, CancellationToken stoppingToken)
    {
        try
        {
            return await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    private static string ReadVersion()
    {
        var assembly = System.Reflection.Assembly.GetEntryAssembly() ?? typeof(HostHeartbeatService).Assembly;
        var informational = System.Reflection.CustomAttributeExtensions
            .GetCustomAttribute<System.Reflection.AssemblyInformationalVersionAttribute>(assembly)?.InformationalVersion;

        // The source revision after the plus sign is of no use to an operator who reads a version.
        return (informational ?? assembly.GetName().Version?.ToString() ?? "0.0.0").Split('+')[0];
    }
}
