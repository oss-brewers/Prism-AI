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

/// <summary>The queues a host's worker serves, read from <c>PrismRag:Jobs</c>.</summary>
public sealed class JobWorkerOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "PrismRag:Jobs";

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
    public const string MeterName = "PrismRag.Jobs";

    private readonly Meter _meter = new(MeterName);
    private readonly ConcurrentDictionary<string, QueueStats> _stats = new(StringComparer.Ordinal);
    private readonly Histogram<double> _duration;
    private readonly Counter<long> _outcomes;

    /// <summary>Creates the instruments.</summary>
    public JobMetrics()
    {
        _meter.CreateObservableGauge("prismrag.jobs.queue.depth", () => _stats.Values.Select(stats => new Measurement<long>(stats.Ready, new KeyValuePair<string, object?>("queue", stats.Queue))), "{job}", "Jobs ready to be leased.");
        _meter.CreateObservableGauge("prismrag.jobs.queue.age", () => _stats.Values.Select(stats => new Measurement<double>((stats.OldestReadyAge ?? TimeSpan.Zero).TotalSeconds, new KeyValuePair<string, object?>("queue", stats.Queue))), "s", "How long the oldest ready job has waited.");
        _meter.CreateObservableGauge("prismrag.jobs.queue.dead", () => _stats.Values.Select(stats => new Measurement<long>(stats.DeadLettered, new KeyValuePair<string, object?>("queue", stats.Queue))), "{job}", "Jobs set aside.");
        _duration = _meter.CreateHistogram<double>("prismrag.jobs.duration", "s", "How long a job ran.");
        _outcomes = _meter.CreateCounter<long>("prismrag.jobs.outcomes", "{job}", "Jobs that ended, by outcome.");
    }

    /// <summary>The last statistics read, by queue.</summary>
    public IReadOnlyDictionary<string, QueueStats> Statistics => _stats;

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
    ILogger<JobWorker> logger) : BackgroundService
{
    /// <summary>The name of the source of the job activities, for listeners.</summary>
    public const string SourceName = "PrismRag.Jobs";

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
        var slots = new SemaphoreSlim(served.Concurrency, served.Concurrency);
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
                                await slots.WaitAsync(stoppingToken).ConfigureAwait(false);
                                var free = 1;
                                while (free < served.Concurrency && await slots.WaitAsync(0, CancellationToken.None).ConfigureAwait(false))
                                {
                                    free++;
                                }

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
            slots.Dispose();
        }
    }

    private async Task RunAsync(string name, JobQueueOptions served, LeasedJob job, CancellationToken stoppingToken)
    {
        var envelope = job.Job;
        var started = timeProvider.GetTimestamp();
        var maximum = retryPolicy.MaximumAttempts(envelope.JobType);
        using var activity = Source.StartActivity($"job {envelope.JobType}", ActivityKind.Consumer, envelope.Routing.GetValueOrDefault(JobRouting.TraceParent));
        activity?.SetTag("prismrag.job.id", envelope.JobId);
        activity?.SetTag("prismrag.job.queue", name);
        activity?.SetTag("prismrag.job.attempt", job.Attempt);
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
        activity?.SetTag("prismrag.job.outcome", ended);
        metrics.Ended(name, envelope.JobType, ended, timeProvider.GetElapsedTime(started));
    }

    /// <summary>Runs the handler. Null when it was stopped, by the host stopping or the lease being lost.</summary>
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
                return await registration.Invoke(scope.ServiceProvider, new JobContext(envelope, job.Attempt, maximum), handling).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (handling.IsCancellationRequested)
        {
            return null;
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !handling.IsCancellationRequested)
        {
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
                    await queue.AbandonAsync(job.Token, retry.Delay ?? retryPolicy.DelayAfter(envelope.JobType, job.Attempt), retry.Reason, CancellationToken.None).ConfigureAwait(false);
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
}

/// <summary>Registers the job framework.</summary>
public static class JobWorkerServiceCollectionExtensions
{
    /// <summary>
    /// Registers the registry, the retry policy and the metrics, and the worker for the queues configured under
    /// <c>PrismRag:Jobs:Queues</c>. A host that serves no queue, or has no job queue selected, runs no worker.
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
