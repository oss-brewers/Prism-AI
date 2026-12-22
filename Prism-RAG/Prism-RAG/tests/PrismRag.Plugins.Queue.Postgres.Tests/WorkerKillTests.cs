using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Messaging;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Plugins.Queue.Postgres.Tests;

public sealed class KillTestModule : IPersistenceModule
{
    public static string Name => "killtest";
}

/// <summary>The state a command changes: a document that asks for work.</summary>
public sealed class KillDocument(Guid id, string state)
{
    public Guid Id { get; private set; } = id;

    public string State { get; set; } = state;
}

/// <summary>The effect of the job: a counter that must end at one however often the job runs.</summary>
public sealed class KillEffect(Guid id, int count)
{
    public Guid Id { get; private set; } = id;

    public int Count { get; set; } = count;
}

[EntityConfigurationFor(typeof(KillTestContext))]
internal sealed class KillDocumentConfiguration : IEntityTypeConfiguration<KillDocument>
{
    public void Configure(EntityTypeBuilder<KillDocument> builder) => builder.HasKey(document => document.Id);
}

[EntityConfigurationFor(typeof(KillTestContext))]
internal sealed class KillEffectConfiguration : IEntityTypeConfiguration<KillEffect>
{
    public void Configure(EntityTypeBuilder<KillEffect> builder) => builder.HasKey(effect => effect.Id);
}

public sealed class KillTestContext(DbContextOptions<KillTestContext> options) : ModuleDbContext<KillTestModule>(options)
{
    public DbSet<KillDocument> Documents => Set<KillDocument>();

    public DbSet<KillEffect> Effects => Set<KillEffect>();
}

public sealed record CountJob(Guid Document) : IJobPayload<CountJob>
{
    public static string JobType => "killtest.count";

    public static CountJob FromEnvelope(JobEnvelope envelope) => new(Guid.Parse(envelope.JobId));
}

/// <summary>Counts once per job, whatever the number of runs: the inbox record and the count commit together.</summary>
public sealed class CountHandler(KillTestContext database, TimeProvider timeProvider) : IJobHandler<CountJob>
{
    public const string Consumer = "killtest.count";

    public async Task<JobOutcome> HandleAsync(CountJob payload, JobContext context, CancellationToken cancellationToken)
    {
        await using var transaction = await database.Database.BeginTransactionAsync(cancellationToken);
        if (await InboxGuard.TryBeginAsync(database, Consumer, context.Envelope.JobId, timeProvider.GetUtcNow(), cancellationToken))
        {
            var effect = await database.Effects.SingleAsync(row => row.Id == payload.Document, cancellationToken);
            effect.Count++;
            await database.SaveChangesAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
        return JobOutcome.Completed;
    }
}

public sealed record StopFailingJob(string Id) : IJobPayload<StopFailingJob>
{
    public static string JobType => "killtest.stop-failing";

    public static StopFailingJob FromEnvelope(JobEnvelope envelope) => new(envelope.JobId);
}

/// <summary>
/// Waits until its worker stops, then fails as a call does whose client the stopping host has disposed: not with a
/// cancellation (WP-10.4's scale-in).
/// </summary>
public sealed class StopFailingHandler : IJobHandler<StopFailingJob>
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, TaskCompletionSource> _entered = new(StringComparer.Ordinal);

    public static Task EnteredAsync(string id) => Gate(id).Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

    public async Task<JobOutcome> HandleAsync(StopFailingJob payload, JobContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        Gate(payload.Id).TrySetResult();
        await Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
        throw new ObjectDisposedException("ResiliencePipeline", "This resilience pipeline has been disposed and cannot be used anymore.");
    }

    private static TaskCompletionSource Gate(string id) => _entered.GetOrAdd(id, _ => new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));
}

/// <summary>
/// Exit criterion 3 of phase 1: a job enqueued in the same transaction as a state change takes effect exactly once
/// when workers die. A worker that dies holding a lease is a lease that is never renewed, completed or given back;
/// the queue sees nothing else of it. These tests make that happen at the two points that matter, before and after
/// the job's effect, and let the lease run out on the queue's clock.
/// </summary>
[Trait("Category", "Integration")]
public sealed class WorkerKillTests : IAsyncLifetime
{
    private const string Queue = "killtest";
    private static readonly TimeSpan _visibility = TimeSpan.FromSeconds(30);

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 25, 9, 0, 0, TimeSpan.Zero));
    private QueueDatabase _queueDatabase = null!;
    private PostgresJobQueue _queue = null!;
    private ServiceProvider _services = null!;
    private string _database = null!;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _queueDatabase = await QueueServer.CreateAsync(Cancellation, options => options.PollInterval = TimeSpan.FromMilliseconds(200));
        _database = _queueDatabase.Options.ConnectionString;
        await using (var module = CreateContext())
        {
            await module.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(Cancellation);
        }

        await using (var platform = new InfrastructureDbContext((DbContextOptions<InfrastructureDbContext>)new DbContextOptionsBuilder<InfrastructureDbContext>().UsePrismRagPostgres<InfrastructureDbContext>(_database).Options))
        {
            await platform.GetService<IRelationalDatabaseCreator>().CreateTablesAsync(Cancellation);
        }

        _queue = new PostgresJobQueue(_queueDatabase, _time);
        _services = new ServiceCollection()
            .AddSingleton<TimeProvider>(_time)
            .AddScoped(_ => CreateContext())
            .AddJobHandler<CountJob, CountHandler>()
            .AddJobHandler<StopFailingJob, StopFailingHandler>()
            .BuildServiceProvider();
    }

    public async ValueTask DisposeAsync()
    {
        await _services.DisposeAsync();
        await _queueDatabase.DisposeAsync();
    }

    [Fact]
    public async Task Kill__before_the_effect__the_next_worker_runs_the_job_once_the_lease_runs_out()
    {
        var document = await ChangeStateAndScheduleAsync();
        await DispatchOutboxAsync();
        var dying = await LeaseAsDyingWorkerAsync();

        _time.Advance(_visibility + TimeSpan.FromSeconds(1));
        await RunWorkerUntilDoneAsync();

        dying.Attempt.Should().Be(1);
        (await CountAsync(document)).Should().Be(1);
        (await _queue.GetStatsAsync(Queue, Cancellation)).Should().Match<QueueStats>(stats => stats.Ready + stats.Leased + stats.Delayed + stats.DeadLettered == 0);
    }

    [Fact]
    public async Task Kill__after_the_effect_before_completing__the_rerun_does_not_count_again()
    {
        var document = await ChangeStateAndScheduleAsync();
        await DispatchOutboxAsync();
        var dying = await LeaseAsDyingWorkerAsync();
        await RunHandlerAsync(dying);
        var countedBeforeTheRerun = await CountAsync(document);

        _time.Advance(_visibility + TimeSpan.FromSeconds(1));
        await RunWorkerUntilDoneAsync();

        countedBeforeTheRerun.Should().Be(1);
        (await CountAsync(document)).Should().Be(1, "the inbox remembers that this job's effect was made");
        (await QueueServer.CountAsync(_queueDatabase, $"SELECT count(*) FROM inbox_messages WHERE consumer = '{CountHandler.Consumer}'")).Should().Be(1);
    }

    [Fact]
    public async Task Kill__twice_in_a_row__the_job_still_takes_effect_once()
    {
        var document = await ChangeStateAndScheduleAsync();
        await DispatchOutboxAsync();
        var first = await LeaseAsDyingWorkerAsync();
        await RunHandlerAsync(first);
        _time.Advance(_visibility + TimeSpan.FromSeconds(1));
        var second = await LeaseAsDyingWorkerAsync();
        await RunHandlerAsync(second);

        _time.Advance(_visibility + TimeSpan.FromSeconds(1));
        await RunWorkerUntilDoneAsync();

        second.Attempt.Should().Be(2);
        (await CountAsync(document)).Should().Be(1);
    }

    [Fact]
    public async Task Stop__while_the_job_fails_from_the_stop__gives_it_back_to_the_queue_with_its_attempt_unused()
    {
        var id = IdFactory.System.NewGuid().ToString();
        await _queue.EnqueueAsync(new JobEnvelope { JobId = id, Queue = Queue, JobType = StopFailingJob.JobType }, null, Cancellation);
        using var metrics = new JobMetrics();
        using var worker = Worker(metrics);

        await worker.StartAsync(Cancellation);
        await StopFailingHandler.EnteredAsync(id);
        await worker.StopAsync(Cancellation);
        var again = await _queue.LeaseAsync(new LeaseRequest(Queue, 1, _visibility) { WorkerId = "next" }, Cancellation);

        again.Should().ContainSingle("the job is ready for the next worker at once").Which.Attempt.Should().Be(1, "the stop used no attempt up");
        (await _queue.GetStatsAsync(Queue, Cancellation)).DeadLettered.Should().Be(0);
    }

    [Fact]
    public async Task Rollback__of_the_state_change__enqueues_no_job()
    {
        await using (var context = CreateContext())
        {
            await using var transaction = await context.Database.BeginTransactionAsync(Cancellation);
            Schedule(context, IdFactory.System.NewGuid());
            await context.SaveChangesAsync(Cancellation);
            await transaction.RollbackAsync(Cancellation);
        }

        await DispatchOutboxAsync();

        (await _queue.GetStatsAsync(Queue, Cancellation)).Ready.Should().Be(0);
    }

    private KillTestContext CreateContext() =>
        new((DbContextOptions<KillTestContext>)new DbContextOptionsBuilder<KillTestContext>()
            .UsePrismRagPostgres<KillTestContext>(_database)
            .AddInterceptors(new OutboxInterceptor([], _time))
            .Options);

    /// <summary>The command: the document changes state and its job is scheduled, in one save.</summary>
    private async Task<Guid> ChangeStateAndScheduleAsync()
    {
        var id = IdFactory.System.NewGuid();
        await using var context = CreateContext();
        context.Documents.Add(new KillDocument(id, "queued"));
        context.Effects.Add(new KillEffect(id, 0));
        Schedule(context, id);
        await context.SaveChangesAsync(Cancellation);
        return id;
    }

    private void Schedule(KillTestContext context, Guid document) =>
        new JobScheduler(_time).Schedule(context, new JobEnvelope { JobId = document.ToString(), Queue = Queue, JobType = CountJob.JobType });

    private async Task DispatchOutboxAsync()
    {
        using var dispatcher = new OutboxDispatcher(
            new PersistenceOptions { ConnectionString = _database, ApplicationRole = null },
            new PostgresEventBus(_queueDatabase, _time, NullLogger<PostgresEventBus>.Instance),
            _queue,
            new OutboxOptions(),
            _time,
            NullLogger<OutboxDispatcher>.Instance);
        await dispatcher.DispatchOnceAsync(Cancellation);
    }

    /// <summary>A worker leases the job and dies: its lease is never renewed, completed or given back.</summary>
    private async Task<LeasedJob> LeaseAsDyingWorkerAsync() =>
        (await _queue.LeaseAsync(new LeaseRequest(Queue, 1, _visibility) { WorkerId = "dying" }, Cancellation)).Should().ContainSingle().Subject;

    /// <summary>The dying worker gets as far as the job's effect, which commits, and dies before telling the queue.</summary>
    private async Task RunHandlerAsync(LeasedJob job)
    {
        await using var scope = _services.CreateAsyncScope();
        var registration = new JobRegistry(_services.GetServices<JobRegistration>()).Find(CountJob.JobType)!;
        await registration.Invoke(scope.ServiceProvider, new JobContext(job.Job, job.Attempt, 5), Cancellation);
    }

    /// <summary>A healthy worker serves the queue until the job is gone from it.</summary>
    private async Task RunWorkerUntilDoneAsync()
    {
        using var metrics = new JobMetrics();
        using var worker = Worker(metrics);
        await worker.StartAsync(Cancellation);
        try
        {
            await Eventually.BecomesTrueAsync(
                async () =>
                {
                    var stats = await _queue.GetStatsAsync(Queue, Cancellation);
                    return stats.Ready + stats.Leased + stats.Delayed == 0;
                },
                "the healthy worker to finish the job",
                TimeSpan.FromSeconds(30),
                Cancellation);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None);
        }
    }

    private JobWorker Worker(JobMetrics metrics)
    {
        var options = new JobWorkerOptions();
        options.Queues[Queue] = new JobQueueOptions { VisibilityTimeout = _visibility };
        return new JobWorker(
            _queue,
            new JobRegistry(_services.GetServices<JobRegistration>()),
            new JobRetryPolicy(new JobRetryOptions()),
            metrics,
            options,
            _services.GetRequiredService<IServiceScopeFactory>(),
            _time,
            NullLogger<JobWorker>.Instance);
    }

    private async Task<long> CountAsync(Guid document) =>
        await QueueServer.CountAsync(_queueDatabase, $"SELECT count FROM effects WHERE id = '{document}'");
}
