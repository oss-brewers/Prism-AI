using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Application;

/// <summary>How the dataset scheduler compiles (design document 05, section 13.1), under <c>Prism:Rag:Compilation:Scheduler</c>.</summary>
internal sealed class CompilationSchedulerOptions
{
    public const string Section = "Prism:Rag:Compilation:Scheduler";

    /// <summary>How long a dataset and kind must go without a change before it is compiled, so that a burst is one run.</summary>
    public TimeSpan QuietPeriod { get; set; } = TimeSpan.FromSeconds(60);

    /// <summary>How often the scheduler looks for work when it has room.</summary>
    public TimeSpan PollInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How long a claim lasts without renewal; it is renewed at a third of it while the run goes on.</summary>
    public TimeSpan Lease { get; set; } = TimeSpan.FromMinutes(5);

    /// <summary>The wait after the first failed run of a dataset and kind; it doubles with each further one.</summary>
    public TimeSpan Backoff { get; set; } = TimeSpan.FromSeconds(30);

    /// <summary>The most compile runs at once on this worker (FR-KC-025).</summary>
    public int PerWorker { get; set; } = 2;

    /// <summary>The most compile runs at once of one workspace, on this worker.</summary>
    public int PerWorkspace { get; set; } = 1;

    public string? Problem() =>
        QuietPeriod < TimeSpan.Zero ? "QuietPeriod must not be negative."
        : PollInterval <= TimeSpan.Zero || Lease <= TimeSpan.Zero || Backoff <= TimeSpan.Zero ? "PollInterval, Lease and Backoff must be more than zero."
        : PerWorker < 1 || PerWorkspace < 1 ? "PerWorker and PerWorkspace must be at least 1."
        : null;
}

/// <summary>
/// The dataset scheduler (design document 05, section 13.1; role <c>compilation</c>): it waits for a dataset and kind
/// to go quiet, claims its changes under a lease, compiles them in a run, deletes them on success and releases them with
/// a backoff on failure. A bounded pool keeps to the runs per worker and per workspace (FR-KC-025), and two schedulers
/// never compile the same dataset and kind at once, as the claim is exclusive.
/// </summary>
internal sealed partial class CompilationScheduler(
    IServiceScopeFactory scopes,
    IOptions<CompilationSchedulerOptions> options,
    TimeProvider clock,
    ILogger<CompilationScheduler> logger,
    RoleGate? gate = null) : BackgroundService
{
    private readonly ConcurrentDictionary<string, int> _byWorkspace = new();
    private readonly ConcurrentDictionary<Task, byte> _running = new();
    private int _active;

    /// <summary>The name this scheduler claims under, unique among the workers.</summary>
    public string Replica { get; } = $"{Environment.MachineName}:{Environment.ProcessId}:{IdFactory.System.NewGuid():N}";

    /// <summary>The runs going on now.</summary>
    public int Active => Volatile.Read(ref _active);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (gate is not null && !gate.IsEnabled(HostRoles.Compilation))
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                while (await TryStartAsync(stoppingToken).ConfigureAwait(false))
                {
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception);
            }

            try
            {
                await Task.Delay(options.Value.PollInterval, clock, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        await Task.WhenAll(_running.Keys).ConfigureAwait(false);
    }

    /// <summary>Claims one dataset and kind and starts its run, when the pool has room; false when it did not.</summary>
    public async Task<bool> TryStartAsync(CancellationToken cancellationToken)
    {
        var settings = options.Value;
        if (Active >= settings.PerWorker)
        {
            return false;
        }

        BacklogClaim? claim;
        await using (var scope = scopes.CreateAsyncScope())
        {
            var busy = _byWorkspace.Where(entry => entry.Value >= settings.PerWorkspace).Select(entry => entry.Key).ToList();
            claim = await scope.ServiceProvider.GetRequiredService<BacklogStore>().ClaimAsync(Replica, clock.GetUtcNow(), settings.QuietPeriod, settings.Lease, busy, cancellationToken).ConfigureAwait(false);
        }

        if (claim is null)
        {
            return false;
        }

        Interlocked.Increment(ref _active);
        _byWorkspace.AddOrUpdate(claim.Workspace.Value, 1, (_, count) => count + 1);
        var run = Task.Run(() => RunAsync(claim, cancellationToken), CancellationToken.None);
        _running[run] = 0;
        _ = run.ContinueWith(done => _running.TryRemove(done, out _), TaskScheduler.Default);
        return true;
    }

    /// <summary>Waits until every run this scheduler started has ended.</summary>
    public Task IdleAsync(CancellationToken cancellationToken) => Task.WhenAll(_running.Keys).WaitAsync(cancellationToken);

    private async Task RunAsync(BacklogClaim claim, CancellationToken cancellationToken)
    {
        var settings = options.Value;
        using var renewal = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var renewing = RenewAsync(claim, settings.Lease, renewal.Token);
        try
        {
            using var workspace = WorkspaceScope.Begin(claim.Workspace);
            await using var scope = scopes.CreateAsyncScope();
            var result = await scope.ServiceProvider.GetRequiredService<CompileRunner>().RunAsync(claim, cancellationToken).ConfigureAwait(false);
            await renewal.CancelAsync().ConfigureAwait(false);
            await renewing.ConfigureAwait(false);
            var backlog = scope.ServiceProvider.GetRequiredService<BacklogStore>();
            if (result.IsSuccess)
            {
                await backlog.CompleteAsync(claim, Replica, CancellationToken.None).ConfigureAwait(false);
            }
            else
            {
                LogRunFailed(logger, claim.Kind, claim.Dataset.ToString(), result.Error.Message);
                await backlog.ReleaseAsync(claim, Replica, clock.GetUtcNow(), settings.Backoff, CancellationToken.None).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            LogFailed(logger, exception);
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<BacklogStore>().ReleaseAsync(claim, Replica, clock.GetUtcNow(), settings.Backoff, CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            await renewal.CancelAsync().ConfigureAwait(false);
            await renewing.ConfigureAwait(false);
            _byWorkspace.AddOrUpdate(claim.Workspace.Value, 0, (_, count) => Math.Max(0, count - 1));
            Interlocked.Decrement(ref _active);
        }
    }

    // The claim is renewed at a third of the lease while the run goes on, so that a long run keeps it.
    private async Task RenewAsync(BacklogClaim claim, TimeSpan lease, CancellationToken cancellationToken)
    {
        try
        {
            while (true)
            {
                await Task.Delay(lease / 3, clock, cancellationToken).ConfigureAwait(false);
                await using var scope = scopes.CreateAsyncScope();
                await scope.ServiceProvider.GetRequiredService<BacklogStore>().RenewAsync(claim, Replica, clock.GetUtcNow() + lease, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A look for compilations to run failed; the next one tries again")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The {Kind} compilation of dataset {Dataset} failed; it is retried after a backoff: {Reason}")]
    private static partial void LogRunFailed(ILogger logger, string kind, string dataset, string reason);
}
