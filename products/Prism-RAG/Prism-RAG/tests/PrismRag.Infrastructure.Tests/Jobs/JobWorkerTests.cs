using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Messaging;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Infrastructure.Tests.Persistence;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Plugins;

namespace PrismRag.Infrastructure.Tests.Jobs;

public sealed record TestJob(string Id) : IJobPayload<TestJob>
{
    public static string JobType => "test.job";

    public static TestJob FromEnvelope(JobEnvelope envelope) => new(envelope.JobId);
}

/// <summary>What the test handler does and what it saw.</summary>
public sealed class JobScript
{
    public Func<TestJob, JobContext, CancellationToken, Task<JobOutcome>> Run { get; set; } = (_, _, _) => Task.FromResult(JobOutcome.Completed);

    public ConcurrentQueue<(string Job, int Attempt, WorkspaceId? Workspace, string? TraceId)> Seen { get; } = new();
}

public sealed class TestJobHandler(JobScript script) : IJobHandler<TestJob>
{
    public Task<JobOutcome> HandleAsync(TestJob payload, JobContext context, CancellationToken cancellationToken)
    {
        script.Seen.Enqueue((payload.Id, context.Attempt, WorkspaceScope.CurrentWorkspace, Activity.Current?.TraceId.ToString()));
        return script.Run(payload, context, cancellationToken);
    }
}

/// <summary>A queue that counts renewals and can refuse them, over the in-memory queue.</summary>
public sealed class ObservedQueue(InMemoryJobQueue inner) : IJobQueue
{
    private int _renewals;

    public int Renewals => Volatile.Read(ref _renewals);

    public bool RefuseRenewals { get; set; }

    public ConcurrentQueue<string> Calls { get; } = new();

    public InMemoryJobQueue Inner => inner;

    public QueueCapabilities Capabilities => inner.Capabilities;

    public Task EnqueueAsync(JobEnvelope job, EnqueueOptions? options, CancellationToken cancellationToken) => inner.EnqueueAsync(job, options, cancellationToken);

    public Task<IReadOnlyList<LeasedJob>> LeaseAsync(LeaseRequest request, CancellationToken cancellationToken) => inner.LeaseAsync(request, cancellationToken);

    public Task RenewAsync(LeaseToken token, TimeSpan extension, CancellationToken cancellationToken)
    {
        Interlocked.Increment(ref _renewals);
        return RefuseRenewals ? throw new PermanentPortException("The lease was lost.") : inner.RenewAsync(token, extension, cancellationToken);
    }

    public Task CompleteAsync(LeaseToken token, CancellationToken cancellationToken) => Record("complete", inner.CompleteAsync(token, cancellationToken));

    public Task AbandonAsync(LeaseToken token, TimeSpan? delay, string? reason, CancellationToken cancellationToken) => Record("abandon", inner.AbandonAsync(token, delay, reason, cancellationToken));

    public Task ReleaseAsync(LeaseToken token, CancellationToken cancellationToken) => Record("release", inner.ReleaseAsync(token, cancellationToken));

    public Task DeadLetterAsync(LeaseToken token, string reason, CancellationToken cancellationToken) => Record("dead-letter", inner.DeadLetterAsync(token, reason, cancellationToken));

    public Task<QueueStats> GetStatsAsync(string queue, CancellationToken cancellationToken) => inner.GetStatsAsync(queue, cancellationToken);

    public IAsyncEnumerable<QueueSignal> WaitForWorkAsync(string queue, CancellationToken cancellationToken) => inner.WaitForWorkAsync(queue, cancellationToken);

    private Task Record(string call, Task task)
    {
        Calls.Enqueue(call);
        return task;
    }
}

[Trait("Category", "Component")]
public sealed class JobWorkerTests : IAsyncDisposable
{
    private const string Queue = "work";

    private readonly FakeTimeProvider _time = new(new DateTimeOffset(2026, 11, 25, 9, 0, 0, TimeSpan.Zero));
    private readonly ObservedQueue _queue;
    private readonly JobScript _script = new();
    private readonly JobMetrics _metrics = new();
    private readonly ServiceProvider _services;
    private JobWorker? _worker;

    public JobWorkerTests()
    {
        _queue = new ObservedQueue(new InMemoryJobQueue(_time));
        _services = new ServiceCollection()
            .AddSingleton(_script)
            .AddJobHandler<TestJob, TestJobHandler>()
            .BuildServiceProvider();
    }

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Run__job__runs_in_its_workspace_scope_and_continues_its_trace()
    {
        using var listener = Listen();
        var workspace = WorkspaceId.New();
        var trace = ActivityTraceId.CreateRandom();
        await EnqueueAsync("one", workspace, $"00-{trace}-{ActivitySpanId.CreateRandom()}-01");

        await StartAsync();
        await EndedAsync(1);

        _script.Seen.Should().ContainSingle().Which.Should().Be(("one", 1, (WorkspaceId?)workspace, (string?)trace.ToString()));
        WorkspaceScope.CurrentWorkspace.Should().BeNull();
    }

    [Fact]
    public async Task Run__completed__removes_the_job()
    {
        await EnqueueAsync("one");

        await StartAsync();
        await EndedAsync(1);

        _queue.Calls.Should().Equal("complete");
        (await StatsAsync()).Ready.Should().Be(0);
    }

    [Fact]
    public async Task Run__cancelled__removes_the_job_as_done()
    {
        _script.Run = (_, _, _) => Task.FromResult(JobOutcome.Cancelled);
        await EnqueueAsync("one");

        await StartAsync();
        await EndedAsync(1);

        _queue.Calls.Should().Equal("complete");
    }

    [Fact]
    public async Task Run__retry__gives_the_job_back_with_its_delay_and_runs_it_again_after()
    {
        _script.Run = (job, context, _) => Task.FromResult(job.Id == "one" && context.Attempt == 1 ? JobOutcome.Retry("busy", TimeSpan.FromMinutes(1)) : JobOutcome.Completed);
        await EnqueueAsync("one");

        await StartAsync();
        await EndedAsync(1);
        var delayed = (await StatsAsync()).Delayed;
        await AfterAsync(TimeSpan.FromMinutes(1));
        await EndedAsync(3);

        delayed.Should().Be(1);
        _script.Seen.Where(seen => seen.Job == "one").Select(seen => seen.Attempt).Should().Equal(1, 2);
        _queue.Calls.Should().StartWith("abandon").And.HaveCount(3).And.Contain("complete");
    }

    [Fact]
    public async Task Run__fail__sets_the_job_aside_with_the_reason()
    {
        _script.Run = (_, _, _) => Task.FromResult(JobOutcome.Fail("The document is corrupt."));
        await EnqueueAsync("one");

        await StartAsync();
        await EndedAsync(1);

        _queue.Inner.DeadLetters.Should().ContainSingle().Which.Reason.Should().Be("The document is corrupt.");
    }

    [Fact]
    public async Task Run__handler_throws__is_retried_by_the_policy_and_set_aside_after_the_last_attempt()
    {
        _script.Run = (job, _, _) => job.Id == "one" ? throw new InvalidOperationException("boom") : Task.FromResult(JobOutcome.Completed);
        await EnqueueAsync("one");

        await StartAsync(retry: new JobRetryOptions { MaximumAttempts = 2, BaseDelay = TimeSpan.FromSeconds(10), Jitter = 0 });
        await EndedAsync(1);
        var delayed = (await StatsAsync()).Delayed;
        await AfterAsync(TimeSpan.FromSeconds(10));
        await Eventually.BecomesTrueAsync(() => _queue.Inner.DeadLetters.Count == 1, "the job to be set aside on its last attempt", cancellationToken: Cancellation);

        delayed.Should().Be(1);
        _queue.Inner.DeadLetters.Single().Reason.Should().Be("Gave up after 2 attempt(s): boom");
    }

    [Fact]
    public async Task Run__no_handler_for_the_type__sets_the_job_aside()
    {
        await _queue.EnqueueAsync(new JobEnvelope { JobId = "stray", Queue = Queue, JobType = "unknown.type" }, null, Cancellation);

        await StartAsync();
        await EndedAsync(1);

        _queue.Inner.DeadLetters.Should().ContainSingle().Which.Reason.Should().Contain("unknown.type");
    }

    [Fact]
    public async Task Run__long_job__renews_its_lease_so_no_one_else_takes_it()
    {
        var release = new TaskCompletionSource<JobOutcome>(TaskCreationOptions.RunContinuationsAsynchronously);
        _script.Run = (_, _, _) => release.Task;
        await EnqueueAsync("long");

        await StartAsync(visibility: TimeSpan.FromSeconds(30));
        await Eventually.BecomesTrueAsync(() => !_script.Seen.IsEmpty, "the job to start", cancellationToken: Cancellation);
        _time.Advance(TimeSpan.FromSeconds(10));
        await Eventually.BecomesTrueAsync(() => _queue.Renewals == 1, "the lease to be renewed at a third of its term", cancellationToken: Cancellation);
        _time.Advance(TimeSpan.FromSeconds(25));
        var stolen = await _queue.LeaseAsync(new LeaseRequest(Queue, 1, TimeSpan.FromSeconds(30)), Cancellation);
        release.SetResult(JobOutcome.Completed);
        await EndedAsync(1);

        stolen.Should().BeEmpty("the lease was renewed before its first term ran out");
        _queue.Calls.Should().Equal("complete");
    }

    [Fact]
    public async Task Run__lease_lost__cancels_the_handler_and_reports_nothing()
    {
        _queue.RefuseRenewals = true;
        var cancelled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _script.Run = async (_, _, cancellationToken) =>
        {
            await using (cancellationToken.Register(() => cancelled.TrySetResult()))
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
            }

            return JobOutcome.Completed;
        };
        await EnqueueAsync("lost");

        await StartAsync(visibility: TimeSpan.FromSeconds(30));
        await Eventually.BecomesTrueAsync(() => !_script.Seen.IsEmpty, "the job to start", cancellationToken: Cancellation);
        _time.Advance(TimeSpan.FromSeconds(10));
        await cancelled.Task.WaitAsync(TimeSpan.FromSeconds(30), Cancellation);
        await _worker!.StopAsync(Cancellation);

        _queue.Calls.Should().BeEmpty("another worker may hold the job now, so this one neither completes nor gives it back");
    }

    [Fact]
    public async Task Stop__while_jobs_run__gives_them_back_without_using_up_an_attempt()
    {
        _script.Run = async (_, _, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return JobOutcome.Completed;
        };
        await EnqueueAsync("interrupted");

        await StartAsync();
        await Eventually.BecomesTrueAsync(() => !_script.Seen.IsEmpty, "the job to start", cancellationToken: Cancellation);
        await _worker!.StopAsync(Cancellation);
        var again = await _queue.LeaseAsync(new LeaseRequest(Queue, 1, TimeSpan.FromSeconds(30)), Cancellation);

        _queue.Calls.Should().Equal("release");
        again.Should().ContainSingle().Which.Attempt.Should().Be(1);
        _worker.ExecuteTask!.Status.Should().Be(TaskStatus.RanToCompletion);
    }

    // WP-10.4's scale-in: a job whose host was stopping met the host's services already disposed, and its failure, not a
    // cancellation, used an attempt up and could set the job aside. A failure once the stop has begun is the stop's.
    [Fact]
    public async Task Stop__while_a_job_fails_from_the_stop__gives_it_back_without_using_up_an_attempt()
    {
        _script.Run = async (_, _, cancellationToken) =>
        {
            await Task.Delay(Timeout.Infinite, cancellationToken).ContinueWith(_ => { }, TaskScheduler.Default);
            throw new ObjectDisposedException("ResiliencePipeline", "This resilience pipeline has been disposed and cannot be used anymore.");
        };
        await EnqueueAsync("interrupted");

        await StartAsync();
        await Eventually.BecomesTrueAsync(() => !_script.Seen.IsEmpty, "the job to start", cancellationToken: Cancellation);
        await _worker!.StopAsync(Cancellation);
        var again = await _queue.LeaseAsync(new LeaseRequest(Queue, 1, TimeSpan.FromSeconds(30)), Cancellation);

        _queue.Calls.Should().Equal("release");
        again.Should().ContainSingle().Which.Attempt.Should().Be(1);
    }

    [Fact]
    public async Task Run__many_jobs__never_run_more_at_once_than_the_concurrency()
    {
        var running = 0;
        var most = 0;
        var gate = new SemaphoreSlim(0);
        _script.Run = async (_, _, cancellationToken) =>
        {
            var now = Interlocked.Increment(ref running);
            InterlockedMax(ref most, now);
            await gate.WaitAsync(cancellationToken);
            Interlocked.Decrement(ref running);
            return JobOutcome.Completed;
        };
        for (var index = 0; index < 6; index++)
        {
            await EnqueueAsync($"job-{index}");
        }

        await StartAsync(concurrency: 2);

        // Released only once two handlers are inside at once: a job seen is not yet a job running.
        await Eventually.BecomesTrueAsync(() => Volatile.Read(ref running) == 2, "two jobs to run at once", cancellationToken: Cancellation);
        gate.Release(6);
        await EndedAsync(6);

        most.Should().Be(2);
        _script.Seen.Should().HaveCount(6);
    }

    [Fact]
    public async Task Run__statistics__are_read_for_the_metrics()
    {
        await _queue.EnqueueAsync(new JobEnvelope { JobId = "later", Queue = Queue, JobType = TestJob.JobType }, new EnqueueOptions { Delay = TimeSpan.FromHours(1) }, Cancellation);

        await StartAsync();
        await Eventually.BecomesTrueAsync(() => _metrics.Statistics.ContainsKey(Queue), "the worker to read the queue's statistics", cancellationToken: Cancellation);

        _metrics.Statistics[Queue].Delayed.Should().Be(1);
    }

    public async ValueTask DisposeAsync()
    {
        if (_worker is not null)
        {
            await _worker.StopAsync(CancellationToken.None);
            _worker.Dispose();
        }

        _metrics.Dispose();
        await _services.DisposeAsync();
    }

    private static ActivityListener Listen()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == JobWorker.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int current;
        while ((current = Volatile.Read(ref target)) < value && Interlocked.CompareExchange(ref target, value, current) != current)
        {
        }
    }

    private Task EnqueueAsync(string id, WorkspaceId? workspace = null, string? traceParent = null) =>
        _queue.EnqueueAsync(
            new JobEnvelope
            {
                JobId = id,
                Queue = Queue,
                JobType = TestJob.JobType,
                Workspace = workspace,
                Routing = traceParent is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [JobRouting.TraceParent] = traceParent },
            },
            null,
            Cancellation);

    private async Task StartAsync(int concurrency = 1, TimeSpan? visibility = null, JobRetryOptions? retry = null)
    {
        var options = new JobWorkerOptions();
        options.Queues[Queue] = new JobQueueOptions { Concurrency = concurrency, VisibilityTimeout = visibility ?? TimeSpan.FromMinutes(5) };
        _worker = new JobWorker(
            _queue,
            new JobRegistry(_services.GetServices<JobRegistration>()),
            new JobRetryPolicy(retry ?? new JobRetryOptions(), () => 0.5),
            _metrics,
            options,
            _services.GetRequiredService<IServiceScopeFactory>(),
            _time,
            NullLogger<JobWorker>.Instance);
        await _worker.StartAsync(Cancellation);
    }

    private Task EndedAsync(int count) =>
        Eventually.BecomesTrueAsync(() => _queue.Calls.Count >= count, $"{count} job(s) to end", cancellationToken: Cancellation);

    // The in-memory queue signals waiting workers when work arrives, not when time passes: after moving the
    // clock, a second job wakes the worker, which then finds the delayed job too.
    private async Task AfterAsync(TimeSpan delay)
    {
        _time.Advance(delay);
        await EnqueueAsync("nudge");
    }

    private Task<QueueStats> StatsAsync() => _queue.GetStatsAsync(Queue, Cancellation);
}

[Trait("Category", "Unit")]
public sealed class JobRetryPolicyTests
{
    [Fact]
    public void Delay__grows_exponentially_from_the_base()
    {
        var policy = new JobRetryPolicy(new JobRetryOptions { BaseDelay = TimeSpan.FromSeconds(5), Jitter = 0 });

        Enumerable.Range(1, 4).Select(attempt => policy.DelayAfter("any", attempt).TotalSeconds).Should().Equal(5, 10, 20, 40);
    }

    [Theory]
    [InlineData(0.0, 8)]
    [InlineData(0.5, 10)]
    [InlineData(1.0, 12)]
    public void Delay__strays_within_the_jitter(double sample, double seconds)
    {
        var policy = new JobRetryPolicy(new JobRetryOptions { BaseDelay = TimeSpan.FromSeconds(5), Jitter = 0.2 }, () => sample);

        policy.DelayAfter("any", 2).TotalSeconds.Should().BeApproximately(seconds, 0.001);
    }

    [Fact]
    public void Delay__never_exceeds_the_maximum_even_with_jitter()
    {
        var policy = new JobRetryPolicy(new JobRetryOptions { BaseDelay = TimeSpan.FromSeconds(5), MaximumDelay = TimeSpan.FromMinutes(1), Jitter = 0.2 }, () => 1.0);

        policy.DelayAfter("any", 20).Should().Be(TimeSpan.FromMinutes(1));
    }

    [Fact]
    public void Policy__a_job_type_with_settings_of_its_own__uses_them()
    {
        var options = new JobRetryOptions { MaximumAttempts = 5, BaseDelay = TimeSpan.FromSeconds(5), Jitter = 0 };
        options.JobTypes["ingestion.parse"] = new JobTypeRetryOptions { MaximumAttempts = 3, BaseDelay = TimeSpan.FromSeconds(30), MaximumDelay = TimeSpan.FromSeconds(45) };
        var policy = new JobRetryPolicy(options);

        policy.MaximumAttempts("ingestion.parse").Should().Be(3);
        policy.MaximumAttempts("other").Should().Be(5);
        policy.DelayAfter("ingestion.parse", 1).Should().Be(TimeSpan.FromSeconds(30));
        policy.DelayAfter("ingestion.parse", 2).Should().Be(TimeSpan.FromSeconds(45));
    }

    [Fact]
    public void Policy__default_jitter_sample__stays_within_bounds()
    {
        var policy = new JobRetryPolicy(new JobRetryOptions { BaseDelay = TimeSpan.FromSeconds(10), Jitter = 0.2 });

        Enumerable.Range(0, 50).Select(_ => policy.DelayAfter("any", 1).TotalSeconds).Should().OnlyContain(seconds => seconds >= 8 && seconds <= 12);
    }
}

[Trait("Category", "Unit")]
public sealed class JobRegistrationTests
{
    [Fact]
    public void Registry__two_handlers_for_one_type__are_refused()
    {
        var services = new ServiceCollection().AddJobHandler<TestJob, TestJobHandler>().AddJobHandler<TestJob, TestJobHandler>();
        using var provider = services.BuildServiceProvider();

        var act = () => new JobRegistry(provider.GetServices<JobRegistration>());

        act.Should().Throw<InvalidOperationException>().WithMessage("*'test.job' has two handlers*");
    }

    [Fact]
    public void Jobs__configured_queues_and_a_job_queue__run_the_worker()
    {
        using var provider = Host(("Prism:Rag:Jobs:Queues:ingestion:Concurrency", "3"), ("Prism:Rag:Jobs:Retry:MaximumAttempts", "7"));

        provider.GetServices<IHostedService>().Should().ContainSingle(service => service is JobWorker);
        var options = provider.GetRequiredService<JobWorkerOptions>();
        options.Queues["ingestion"].Concurrency.Should().Be(3);
        provider.GetRequiredService<JobRetryPolicy>().MaximumAttempts("any").Should().Be(7);
        provider.GetRequiredService<JobRegistry>().JobTypes.Should().Contain(TestJob.JobType);
    }

    [Fact]
    public void Jobs__no_queue_configured__run_no_worker()
    {
        using var provider = Host();

        provider.GetServices<IHostedService>().Should().BeEmpty();
    }

    [Fact]
    public void Jobs__queues_but_no_job_queue_selected__run_no_worker()
    {
        var services = new ServiceCollection().AddLogging();
        services.AddPrismRagJobs(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Prism:Rag:Jobs:Queues:ingestion:Concurrency"] = "1" }).Build());
        services.AddPrismRagJobs(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        provider.GetServices<IHostedService>().Should().ContainSingle().Which.Should().NotBeOfType<JobWorker>();
    }

    [Fact]
    public void Schedule__inside_a_trace__carries_the_trace_into_the_jobs_routing()
    {
        using var activity = new Activity("change").Start();
        using var context = TestDbContext.Offline();

        new JobScheduler(TimeProvider.System).Schedule(context, new JobEnvelope { JobId = "j", Queue = "q", JobType = "t" });

        var row = context.ChangeTracker.Entries<OutboxMessage>().Single().Entity;
        System.Text.Json.JsonSerializer.Deserialize<ScheduledJob>(row.Payload, OutboxJson.Options)!.Job.Routing.Should().Contain(JobRouting.TraceParent, activity.Id!);
    }

    private static ServiceProvider Host(params (string Key, string? Value)[] settings)
    {
        var services = new ServiceCollection().AddLogging().AddSingleton(new JobScript()).AddJobHandler<TestJob, TestJobHandler>();
        services.AddSingleton<IJobQueue>(new InMemoryJobQueue());
        services.AddPrismRagJobs(new ConfigurationBuilder().AddInMemoryCollection(settings.ToDictionary(setting => setting.Key, setting => setting.Value)).Build());
        return services.BuildServiceProvider();
    }
}
