using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Operations;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Infrastructure.Tenancy;

namespace PrismRag.Infrastructure.Jobs;

/// <summary>How a worker serves one queue.</summary>
public sealed class JobQueueOptions
{
    /// <summary>How many jobs of the queue run at once in this host.</summary>
    public int Concurrency { get; set; } = 1;

    /// <summary>How long a lease lasts before it is renewed. The worker renews at a third of it.</summary>
    public TimeSpan VisibilityTimeout { get; set; } = TimeSpan.FromMinutes(5);
}

/// <summary>The runtime settings of the job workers (FR-ADM-003).</summary>
public static class JobSettings
{
    /// <summary>The most jobs of one queue a host may run at once.</summary>
    public const int MaximumConcurrency = 256;

    /// <summary>
    /// How many jobs of each queue every host that serves it runs at once, by queue name, overriding the configured
    /// concurrency (<c>Prism:Rag:Jobs:Queues:{queue}:Concurrency</c>); a queue not named keeps its configured value. A
    /// change applies on every host within seconds, to the jobs it leases next.
    /// </summary>
    public static readonly SettingKey<Dictionary<string, int>> Concurrency = new(
        "jobs.concurrency",
        [],
        SettingScope.Platform,
        "How many jobs of each queue every host that serves it runs at once, by queue name, such as {\"ingestion\": 4}; a queue not named keeps its configured concurrency.",
        value => value.All(entry => entry.Key.Length > 0 && entry.Value is >= 1 and <= MaximumConcurrency) ? null : $"Give each queue by name a number from 1 to {MaximumConcurrency}.");
}

/// <summary>The queues a host's worker serves, read from <c>Prism:Rag:Jobs</c>.</summary>
public sealed class JobWorkerOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Jobs";

    /// <summary>The queues this host serves, by name. A host serves none unless configured.</summary>
    public Dictionary<string, JobQueueOptions> Queues { get; } = new(StringComparer.Ordinal);

    /// <summary>How often the queue statistics behind the depth and age metrics are read.</summary>
    public TimeSpan StatisticsInterval { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>How long the worker waits before it tries again after the queue failed.</summary>
    public TimeSpan ErrorDelay { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>The retry policy's settings.</summary>
    public JobRetryOptions Retry { get; } = new();

    /// <summary>The name the worker leases under, for diagnosis.</summary>
    public string WorkerId { get; set; } = $"{Environment.MachineName}:{Environment.ProcessId}";
}

/// <summary>
/// The metrics of the jobs (meter <c>PrismRag.Jobs</c>): the depth and the age of the oldest ready job of every
/// served queue, the duration of each job, and the count of each outcome.
/// </summary>
public sealed class JobMetrics : IDisposable
{
    /// <summary>The meter's name.</summary>
    public const string MeterName = "Prism.Rag.Jobs";

    private readonly Meter _meter = new(MeterName);
    private readonly ConcurrentDictionary<string, QueueStats> _stats = new(StringComparer.Ordinal);
    private readonly Histogram<double> _duration;
    private readonly Counter<long> _outcomes;

    /// <summary>Creates the instruments.</summary>
    public JobMetrics()
    {
        _meter.CreateObservableGauge("prism.rag.jobs.queue.depth", () => _stats.Values.Select(stats => new Measurement<long>(stats.Ready, new KeyValuePair<string, object?>("queue", stats.Queue))), "{job}", "Jobs ready to be leased.");
        _meter.CreateObservableGauge("prism.rag.jobs.queue.age", () => _stats.Values.Select(stats => new Measurement<double>((stats.OldestReadyAge ?? TimeSpan.Zero).TotalSeconds, new KeyValuePair<string, object?>("queue", stats.Queue))), "s", "How long the oldest ready job has waited.");
        _meter.CreateObservableGauge("prism.rag.jobs.queue.dead", () => _stats.Values.Select(stats => new Measurement<long>(stats.DeadLettered, new KeyValuePair<string, object?>("queue", stats.Queue))), "{job}", "Jobs set aside.");
        _duration = _meter.CreateHistogram<double>("prism.rag.jobs.duration", "s", "How long a job ran.");
        _outcomes = _meter.CreateCounter<long>("prism.rag.jobs.outcomes", "{job}", "Jobs that ended, by outcome.");
    }

    private readonly ConcurrentDictionary<string, int> _limits = new(StringComparer.Ordinal);

    /// <summary>The last statistics read, by queue.</summary>
    public IReadOnlyDictionary<string, QueueStats> Statistics => _stats;

    /// <summary>How many jobs of each served queue this host runs at once now, by queue.</summary>
    public IReadOnlyDictionary<string, int> Concurrency => _limits;

    /// <summary>Records how many jobs of a queue this host runs at once.</summary>
    public void Limit(string queue, int concurrency) => _limits[queue] = concurrency;

    /// <summary>Records the statistics of a queue.</summary>
    public void Observe(QueueStats stats)
    {
        ArgumentNullException.ThrowIfNull(stats);
        _stats[stats.Queue] = stats;
    }

    /// <summary>Records the end of a job.</summary>
    public void Ended(string queue, string jobType, string outcome, TimeSpan duration)
    {
        var tags = new TagList { { "queue", queue }, { "job_type", jobType }, { "outcome", outcome } };
        _duration.Record(duration.TotalSeconds, tags);
        _outcomes.Add(1, tags);
    }

    /// <inheritdoc />
    public void Dispose() => _meter.Dispose();
}

/// <summary>
/// Runs the jobs of the queues a host serves (design document 05, section 2.3). Per queue it waits for work,
/// leases as many jobs as it has free slots, and runs each in a scope of its own, in the job's workspace and
/// trace, renewing the lease while the handler runs. It tells the queue how each job ended: completed or
/// cancelled jobs are removed, a retry is given back with a delay until the job has had its attempts, a failure
/// is set aside. On shutdown it gives running jobs back without counting the attempt.
/// </summary>
public sealed partial class JobWorker(
    IJobQueue queue,
    JobRegistry registry,
    JobRetryPolicy retryPolicy,
    JobMetrics metrics,
    JobWorkerOptions options,
    IServiceScopeFactory scopes,
    TimeProvider timeProvider,
    ILogger<JobWorker> logger,
    ISettings? settings = null) : BackgroundService
{
    /// <summary>How long a worker whose every slot is taken waits before it reads its concurrency again.</summary>
    internal static readonly TimeSpan ConcurrencyRefresh = TimeSpan.FromSeconds(5);

    /// <summary>The name of the source of the job activities, for listeners.</summary>
    public const string SourceName = "Prism.Rag.Jobs";

    /// <summary>The source of the job activities.</summary>
    public static readonly ActivitySource Source = new(SourceName);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var loops = options.Queues.Select(served => ServeAsync(served.Key, served.Value, stoppingToken)).ToList();
        loops.Add(ObserveAsync(stoppingToken));
        await Task.WhenAll(loops).ConfigureAwait(false);
    }

    private async Task ServeAsync(string name, JobQueueOptions served, CancellationToken stoppingToken)
    {
        var slots = new JobSlots(served.Concurrency);
        metrics.Limit(name, served.Concurrency);
        var running = new ConcurrentDictionary<Guid, Task>();
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    var signals = queue.WaitForWorkAsync(name, stoppingToken).GetAsyncEnumerator(stoppingToken);
                    await using (signals.ConfigureAwait(false))
                    {
                        while (await signals.MoveNextAsync().ConfigureAwait(false))
                        {
                            // Lease until the queue has nothing more or every slot is taken; a finished job frees a slot.
                            while (true)
                            {
                                var free = await TakeSlotsAsync(name, served, slots, stoppingToken).ConfigureAwait(false);

                                IReadOnlyList<LeasedJob> leased;
                                try
                                {
                                    leased = await queue.LeaseAsync(new LeaseRequest(name, free, served.VisibilityTimeout) { WorkerId = options.WorkerId }, stoppingToken).ConfigureAwait(false);
                                }
                                catch
                                {
                                    slots.Release(free);
                                    throw;
                                }

                                if (free > leased.Count)
                                {
                                    slots.Release(free - leased.Count);
                                }

                                foreach (var job in leased)
                                {
                                    var key = Guid.CreateVersion7(timeProvider.GetUtcNow());
                                    running[key] = Task.Run(
                                        async () =>
                                        {
                                            try
                                            {
                                                await RunAsync(name, served, job, stoppingToken).ConfigureAwait(false);
                                            }
                                            finally
                                            {
                                                running.TryRemove(key, out _);
                                                slots.Release();
                                            }
                                        },
                                        CancellationToken.None);
                                }

                                if (leased.Count == 0)
                                {
                                    break;
                                }
                            }
                        }
                    }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    break;
                }
                catch (Exception exception) when (exception is PortException or TimeoutException or InvalidOperationException or System.Data.Common.DbException)
                {
                    LogQueueFailed(logger, name, exception);
                    if (!await PauseAsync(stoppingToken).ConfigureAwait(false))
                    {
                        break;
                    }
                }
            }
        }
        finally
        {
            // Running jobs see the stop through their token and give themselves back; wait for them.
            await Task.WhenAll(running.Values).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Takes every free slot once one is free, after reading the queue's concurrency from the runtime settings; while
    /// every slot is taken it reads the concurrency again at intervals, so that a raised limit applies at once.
    /// </summary>
    private async Task<int> TakeSlotsAsync(string name, JobQueueOptions served, JobSlots slots, CancellationToken stoppingToken)
    {
        while (true)
        {
            var limit = await ConcurrencyAsync(name, served, stoppingToken).ConfigureAwait(false);
            if (slots.Limit != limit)
            {
                slots.Limit = limit;
                metrics.Limit(name, limit);
            }

            var taken = slots.TryTakeAll();
            if (taken > 0)
            {
                return taken;
            }

            await slots.WaitAsync(ConcurrencyRefresh, timeProvider, stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task<int> ConcurrencyAsync(string name, JobQueueOptions served, CancellationToken stoppingToken)
    {
        if (settings is null)
        {
            return served.Concurrency;
        }

        try
        {
            var overrides = await settings.GetAsync(JobSettings.Concurrency, null, stoppingToken).ConfigureAwait(false);
            return overrides.TryGetValue(name, out var concurrency) && concurrency is >= 1 and <= JobSettings.MaximumConcurrency ? concurrency : served.Concurrency;
        }
        catch (Exception exception) when (exception is System.Data.Common.DbException or InvalidOperationException or TimeoutException)
        {
            // Without the settings the configured concurrency serves.
            LogQueueFailed(logger, name, exception);
            return served.Concurrency;
        }
    }

    private async Task RunAsync(string name, JobQueueOptions served, LeasedJob job, CancellationToken stoppingToken)
    {
        var envelope = job.Job;
        var started = timeProvider.GetTimestamp();
        var maximum = retryPolicy.MaximumAttempts(envelope.JobType);
        using var activity = Source.StartActivity($"job {envelope.JobType}", ActivityKind.Consumer, envelope.Routing.GetValueOrDefault(JobRouting.TraceParent));
        activity?.SetTag("prism.rag.job.id", envelope.JobId);
        activity?.SetTag("prism.rag.job.queue", name);
        activity?.SetTag("prism.rag.job.attempt", job.Attempt);
        using var workspace = envelope.Workspace is { IsEmpty: false } id ? WorkspaceScope.Begin(id) : null;
        var keeper = new LeaseKeeper(this, job.Token, served.VisibilityTimeout, stoppingToken);
        JobOutcome? outcome = null;
        bool leaseLost;
        await using (keeper.ConfigureAwait(false))
        {
            outcome = await HandleAsync(envelope, job, maximum, keeper.Handling).ConfigureAwait(false);
            await keeper.StopAsync(CancellationToken.None).ConfigureAwait(false);
            leaseLost = keeper.Lost;
        }

        var ended = await SettleAsync(envelope, job, maximum, outcome, leaseLost, stoppingToken.IsCancellationRequested).ConfigureAwait(false);
        activity?.SetTag("prism.rag.job.outcome", ended);
        metrics.Ended(name, envelope.JobType, ended, timeProvider.GetElapsedTime(started));
    }

    /// <summary>
    /// Runs the handler. Null when it was stopped, by the host stopping or the lease being lost: then whatever the handler
    /// threw is taken for the stop's, as a handler that goes on after its host began to stop may meet the host's services
    /// disposed (WP-10.4's scale-in failed documents so), and the job goes back without using an attempt up.
    /// </summary>
    private async Task<JobOutcome?> HandleAsync(JobEnvelope envelope, LeasedJob job, int maximum, CancellationToken handling)
    {
        try
        {
            if (registry.Find(envelope.JobType) is not { } registration)
            {
                return JobOutcome.Fail($"No handler is registered for the job type '{envelope.JobType}'.");
            }

            var scope = scopes.CreateAsyncScope();
            await using (scope.ConfigureAwait(false))
            {
                // A tenant being erased has its queued jobs dropped (L09, section 9): only its erasure runs.
                if (envelope.Workspace is { IsEmpty: false } tenant && !string.Equals(envelope.JobType, TenantErasure.EraseJobType, StringComparison.Ordinal)
                    && scope.ServiceProvider.GetService<PrismRag.Abstractions.Access.ITenantDirectory>() is { } tenants
                    && await tenants.StateAsync(tenant, handling).ConfigureAwait(false) == PrismRag.Abstractions.Access.TenantLifecycleState.Erasing)
                {
                    LogDroppedForErasure(logger, envelope.JobType, envelope.JobId, tenant);
                    return JobOutcome.Cancelled;
                }

                return await registration.Invoke(scope.ServiceProvider, new JobContext(envelope, job.Attempt, maximum), handling).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (handling.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !handling.IsCancellationRequested)
        {
            if (handling.IsCancellationRequested)
            {
                LogFailedWhileStopping(logger, envelope.JobType, envelope.JobId, exception);
                return null;
            }

            LogHandlerFailed(logger, envelope.JobType, envelope.JobId, job.Attempt, exception);
            return JobOutcome.Retry(exception.Message);
        }
    }

    /// <summary>Tells the queue how the job ended, and returns the name of what was done.</summary>
    private async Task<string> SettleAsync(JobEnvelope envelope, LeasedJob job, int maximum, JobOutcome? outcome, bool leaseLost, bool stopping)
    {
        try
        {
            switch (outcome)
            {
                case null when leaseLost:
                    LogLeaseLost(logger, envelope.JobType, envelope.JobId);
                    return "lease_lost";
                case null:
                    // The worker is stopping: the job goes back without using an attempt up.
                    await queue.ReleaseAsync(job.Token, CancellationToken.None).ConfigureAwait(false);
                    return stopping ? "released" : "lease_lost";
                case CompletedJobOutcome or CancelledJobOutcome:
                    await queue.CompleteAsync(job.Token, CancellationToken.None).ConfigureAwait(false);
                    return outcome.Name;
                case RetryJobOutcome retry when job.Attempt >= maximum:
                    await queue.DeadLetterAsync(job.Token, $"Gave up after {job.Attempt} attempt(s): {retry.Reason}", CancellationToken.None).ConfigureAwait(false);
                    return "dead_lettered";
                case RetryJobOutcome retry:
                    var delay = retry.Delay ?? retryPolicy.DelayAfter(envelope.JobType, job.Attempt);
                    await queue.AbandonAsync(job.Token, delay, retry.Reason, CancellationToken.None).ConfigureAwait(false);
                    LogRetrying(logger, envelope.JobType, envelope.JobId, job.Attempt, maximum, delay, retry.Reason);
                    return outcome.Name;
                case FailedJobOutcome fail:
                    await queue.DeadLetterAsync(job.Token, fail.Reason, CancellationToken.None).ConfigureAwait(false);
                    return "dead_lettered";
                default:
                    throw new InvalidOperationException($"Unknown job outcome {outcome}.");
            }
        }
        catch (PermanentPortException exception)
        {
            // The lease ran out before the outcome reached the queue; another worker may hold the job now.
            LogSettleFailed(logger, envelope.JobType, envelope.JobId, exception);
            return "lease_lost";
        }
    }

    /// <summary>
    /// Renews a job's lease at a third of its term while the handler runs. A renewal the queue refuses means
    /// the lease is lost: the handler is cancelled, because another worker may run the job now.
    /// </summary>
    private sealed class LeaseKeeper : IAsyncDisposable
    {
        private readonly CancellationTokenSource _lost = new();
        private readonly CancellationTokenSource _handling;
        private readonly CancellationTokenSource _renewing;
        private readonly Task _renewal;

        public LeaseKeeper(JobWorker worker, LeaseToken token, TimeSpan visibility, CancellationToken stoppingToken)
        {
            _handling = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, _lost.Token);
            _renewing = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            _renewal = worker.RenewAsync(token, visibility, _lost, _renewing.Token);
        }

        public CancellationToken Handling => _handling.Token;

        public bool Lost => _lost.IsCancellationRequested;

        public async Task StopAsync(CancellationToken cancellationToken)
        {
            await _renewing.CancelAsync().ConfigureAwait(false);
            await _renewal.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        public async ValueTask DisposeAsync()
        {
            await StopAsync(CancellationToken.None).ConfigureAwait(false);
            _renewing.Dispose();
            _handling.Dispose();
            _lost.Dispose();
        }
    }

    private async Task RenewAsync(LeaseToken token, TimeSpan visibility, CancellationTokenSource lost, CancellationToken cancellationToken)
    {
        var interval = visibility / 3;
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await Task.Delay(interval, timeProvider, cancellationToken).ConfigureAwait(false);
                await queue.RenewAsync(token, visibility, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (PermanentPortException)
            {
                await lost.CancelAsync().ConfigureAwait(false);
                return;
            }
            catch (Exception exception) when (exception is TransientPortException or TimeoutException or System.Data.Common.DbException)
            {
                // The next renewal comes before the lease runs out; one that fails here is tried again then.
                LogRenewFailed(logger, exception);
            }
        }
    }

    private async Task ObserveAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            foreach (var name in options.Queues.Keys)
            {
                try
                {
                    metrics.Observe(await queue.GetStatsAsync(name, stoppingToken).ConfigureAwait(false));
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception exception) when (exception is PortException or TimeoutException or System.Data.Common.DbException)
                {
                    LogQueueFailed(logger, name, exception);
                }
            }

            try
            {
                await Task.Delay(options.StatisticsInterval, timeProvider, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task<bool> PauseAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(options.ErrorDelay, timeProvider, stoppingToken).ConfigureAwait(false);
            return true;
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            return false;
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Error, Message = "The queue {Queue} failed; the worker tries again shortly")]
    private static partial void LogQueueFailed(ILogger logger, string queue, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "Job {JobType} {JobId} failed on attempt {Attempt}")]
    private static partial void LogHandlerFailed(ILogger logger, string jobType, string jobId, int attempt, Exception exception);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "Job {JobType} {JobId} lost its lease; another worker may run it")]
    private static partial void LogLeaseLost(ILogger logger, string jobType, string jobId);

    [LoggerMessage(EventId = 4, Level = LogLevel.Warning, Message = "The outcome of job {JobType} {JobId} did not reach the queue")]
    private static partial void LogSettleFailed(ILogger logger, string jobType, string jobId, Exception exception);

    [LoggerMessage(EventId = 5, Level = LogLevel.Warning, Message = "A lease could not be renewed; the next renewal tries again")]
    private static partial void LogRenewFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 6, Level = LogLevel.Information, Message = "Job {JobType} {JobId} failed after its worker began to stop; it is given back without using an attempt up")]
    private static partial void LogFailedWhileStopping(ILogger logger, string jobType, string jobId, Exception exception);

    [LoggerMessage(EventId = 7, Level = LogLevel.Information, Message = "Job {JobType} {JobId} is tried again in {Delay} after attempt {Attempt} of {Maximum}: {Reason}")]
    private static partial void LogRetrying(ILogger logger, string jobType, string jobId, int attempt, int maximum, TimeSpan delay, string reason);

    [LoggerMessage(EventId = 8, Level = LogLevel.Information, Message = "Job {JobType} {JobId} is dropped: its tenant {Tenant} is being erased")]
    private static partial void LogDroppedForErasure(ILogger logger, string jobType, string jobId, PrismRag.SharedKernel.Ids.TenantId tenant);
}

/// <summary>
/// The slots of one queue's jobs in a worker: how many may run at once, a limit that can change while jobs run. Taking
/// never goes over the limit; a lowered limit lets the running jobs finish and takes no more until they are under it.
/// </summary>
internal sealed class JobSlots(int limit)
{
    private readonly Lock _gate = new();
    private TaskCompletionSource _freed = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private int _limit = limit;
    private int _taken;

    /// <summary>How many jobs may run at once.</summary>
    public int Limit
    {
        get
        {
            lock (_gate)
            {
                return _limit;
            }
        }

        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            lock (_gate)
            {
                _limit = value;
                Signal();
            }
        }
    }

    /// <summary>How many are taken.</summary>
    public int Taken
    {
        get
        {
            lock (_gate)
            {
                return _taken;
            }
        }
    }

    /// <summary>Takes every free slot; none when none is free.</summary>
    public int TryTakeAll()
    {
        lock (_gate)
        {
            var free = Math.Max(0, _limit - _taken);
            _taken += free;
            return free;
        }
    }

    /// <summary>Gives slots back.</summary>
    public void Release(int count = 1)
    {
        lock (_gate)
        {
            _taken = Math.Max(0, _taken - count);
            Signal();
        }
    }

    /// <summary>Waits until a slot is given back or the limit changes, or for the time given, whichever comes first.</summary>
    public async Task WaitAsync(TimeSpan timeout, TimeProvider timeProvider, CancellationToken cancellationToken)
    {
        Task freed;
        lock (_gate)
        {
            if (_taken < _limit)
            {
                return;
            }

            freed = _freed.Task;
        }

        try
        {
            await freed.WaitAsync(timeout, timeProvider, cancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException)
        {
            // Time to read the limit again.
        }
    }

    private void Signal()
    {
        var freed = _freed;
        _freed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        freed.TrySetResult();
    }
}

/// <summary>Registers the job framework.</summary>
public static class JobWorkerServiceCollectionExtensions
{
    /// <summary>
    /// Registers the registry, the retry policy and the metrics, and the worker for the queues configured under
    /// <c>Prism:Rag:Jobs:Queues</c>. A host that serves no queue, or has no job queue selected, runs no worker.
    /// </summary>
    public static IServiceCollection AddPrismRagJobs(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(JobWorkerOptions)))
        {
            return services;
        }

        var options = new JobWorkerOptions();
        configuration.GetSection(JobWorkerOptions.Section).Bind(options);
        services.AddSingleton(options);
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton(provider => new JobRegistry(provider.GetServices<JobRegistration>()));
        services.AddSingleton(new JobRetryPolicy(options.Retry));
        services.AddSingleton<JobMetrics>();
        services.AddSetting(JobSettings.Concurrency);
        if (options.Queues.Count > 0)
        {
            services.AddSingleton<IHostedService>(provider => Selected(provider) is { } queue
                ? ActivatorUtilities.CreateInstance<JobWorker>(provider, queue)
                : new NoWorker());
        }

        return services;
    }

    private static IJobQueue? Selected(IServiceProvider provider) =>
        provider.GetService<PortResolver<IJobQueue>>() is { } resolver
            ? resolver.TryResolve(out var queue) ? queue : null
            : provider.GetService<IJobQueue>();

    private sealed class NoWorker : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
