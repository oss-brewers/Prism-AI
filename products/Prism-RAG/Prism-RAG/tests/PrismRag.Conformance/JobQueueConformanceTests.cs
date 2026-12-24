using System.Collections.Concurrent;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Messaging;

namespace PrismRag.Conformance;

/// <summary>
/// <c>TCK-QUEUE</c>: what every <see cref="IJobQueue"/> must do. Derive one class per queue and supply a fixture.
/// Every case uses a queue name of its own, so the cases can share one fixture.
/// </summary>
/// <typeparam name="TFixture">The fixture that creates the queue.</typeparam>
public abstract class JobQueueConformanceTests<TFixture>(TFixture fixture) : ConformanceTests<TFixture>(fixture)
    where TFixture : JobQueueFixture
{
    private static readonly TimeSpan _visibility = TimeSpan.FromSeconds(2);
    private static readonly TimeSpan _pastVisibility = TimeSpan.FromSeconds(3);

    private readonly string _queue = Unique("tck");

    private IJobQueue Queue => Fixture.Queue;

    [Fact]
    public async Task Enqueue_then_lease__returns_the_job()
    {
        var job = Job("one");
        await Queue.EnqueueAsync(job, null, Cancellation);

        var leased = await LeaseAsync();

        var only = leased.Should().ContainSingle().Subject;
        only.Job.JobId.Should().Be("one");
        only.Job.JobType.Should().Be(job.JobType);
        only.Job.Routing.Should().Contain("stage", "parse");
        only.Attempt.Should().Be(1);
        only.Token.IsEmpty.Should().BeFalse();
    }

    [Fact]
    public async Task Lease__from_an_empty_queue__returns_nothing()
    {
        (await LeaseAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Lease__a_leased_job__is_invisible_to_other_consumers()
    {
        await Queue.EnqueueAsync(Job("one"), null, Cancellation);

        var first = await LeaseAsync();
        var second = await LeaseAsync();

        first.Should().ContainSingle();
        second.Should().BeEmpty();
    }

    [Fact]
    public async Task Lease__after_the_lease_expired__makes_the_job_visible_again()
    {
        await Queue.EnqueueAsync(Job("one"), null, Cancellation);
        var first = (await LeaseAsync()).Single();

        await Fixture.ElapseAsync(_pastVisibility, Cancellation);
        var again = await LeaseAsync();

        var redelivered = again.Should().ContainSingle().Subject;
        redelivered.Job.JobId.Should().Be("one");
        redelivered.Attempt.Should().Be(2);
        redelivered.Token.Should().NotBe(first.Token, "the old lease must not be able to complete the job any more");
        await FluentActions.Awaiting(() => Queue.CompleteAsync(first.Token, Cancellation)).Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task Renew__extends_the_lease_beyond_its_first_term()
    {
        await Queue.EnqueueAsync(Job("one"), null, Cancellation);
        var leased = (await LeaseAsync()).Single();

        await Fixture.ElapseAsync(TimeSpan.FromSeconds(1), Cancellation);
        await Queue.RenewAsync(leased.Token, TimeSpan.FromSeconds(6), Cancellation);
        await Fixture.ElapseAsync(TimeSpan.FromSeconds(2), Cancellation);

        (await LeaseAsync()).Should().BeEmpty("three seconds have passed, but the lease was renewed after one");
        await Queue.CompleteAsync(leased.Token, Cancellation);
    }

    [Fact]
    public async Task Complete__removes_the_job_for_good()
    {
        await Queue.EnqueueAsync(Job("one"), null, Cancellation);
        var leased = (await LeaseAsync()).Single();

        await Queue.CompleteAsync(leased.Token, Cancellation);
        await Fixture.ElapseAsync(_pastVisibility, Cancellation);

        (await LeaseAsync()).Should().BeEmpty();
        var stats = await Queue.GetStatsAsync(_queue, Cancellation);
        (stats.Ready + stats.Leased + stats.Delayed).Should().Be(0);
    }

    [Fact]
    public async Task Abandon__gives_the_job_back_at_once()
    {
        await Queue.EnqueueAsync(Job("one"), null, Cancellation);
        var leased = (await LeaseAsync()).Single();

        await Queue.AbandonAsync(leased.Token, null, "the worker is shutting down", Cancellation);

        (await LeaseAsync()).Should().ContainSingle().Which.Attempt.Should().Be(2);
    }

    [Fact]
    public async Task Abandon__with_a_delay__gives_the_job_back_after_the_delay()
    {
        Requires(Queue.Capabilities, QueueCapabilities.DelayedDelivery);
        await Queue.EnqueueAsync(Job("one"), null, Cancellation);
        var leased = (await LeaseAsync()).Single();

        await Queue.AbandonAsync(leased.Token, TimeSpan.FromSeconds(2), "the model is throttling", Cancellation);
        var early = await LeaseAsync();
        await Fixture.ElapseAsync(TimeSpan.FromSeconds(3), Cancellation);
        var late = await LeaseAsync();

        early.Should().BeEmpty();
        late.Should().ContainSingle();
    }

    [Fact]
    public async Task Enqueue__with_a_deduplication_key__keeps_one_job_while_it_waits()
    {
        Requires(Queue.Capabilities, QueueCapabilities.Deduplication);
        var options = new EnqueueOptions { DeduplicationKey = "document-7" };

        await Queue.EnqueueAsync(Job("first"), options, Cancellation);
        await Queue.EnqueueAsync(Job("second"), options, Cancellation);
        await Queue.EnqueueAsync(Job("other"), new EnqueueOptions { DeduplicationKey = "document-8" }, Cancellation);

        var leased = await LeaseAsync(10);
        leased.Select(job => job.Job.JobId).Should().BeEquivalentTo("first", "other");
    }

    [Fact]
    public async Task Release__gives_the_job_back_at_once_without_counting_the_attempt()
    {
        Requires(Queue.Capabilities, QueueCapabilities.UncountedRelease);
        await Queue.EnqueueAsync(Job("one"), null, Cancellation);
        var leased = (await LeaseAsync()).Single();

        await Queue.ReleaseAsync(leased.Token, Cancellation);

        (await LeaseAsync()).Should().ContainSingle().Which.Attempt.Should().Be(1, "a stopping worker did not use the attempt up");
        await FluentActions.Awaiting(() => Queue.ReleaseAsync(leased.Token, Cancellation)).Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task DeadLetter__after_the_last_attempt__sets_the_job_aside()
    {
        await Queue.EnqueueAsync(Job("poison"), null, Cancellation);

        // The worker decides how often a job is tried. Here it gives up on the third lease.
        for (var attempt = 1; attempt <= 2; attempt++)
        {
            var leased = (await LeaseAsync()).Single();
            leased.Attempt.Should().Be(attempt);
            await Queue.AbandonAsync(leased.Token, null, "failed", Cancellation);
        }

        var last = (await LeaseAsync()).Single();
        last.Attempt.Should().Be(3);
        await Queue.DeadLetterAsync(last.Token, "failed three times", Cancellation);
        await Fixture.ElapseAsync(_pastVisibility, Cancellation);

        (await LeaseAsync()).Should().BeEmpty("a dead-lettered job is never leased again");
        (await Queue.GetStatsAsync(_queue, Cancellation)).DeadLettered.Should().Be(1);
    }

    [Fact]
    public async Task Enqueue__with_a_delay__is_not_leased_early()
    {
        Requires(Queue.Capabilities, QueueCapabilities.DelayedDelivery);
        await Queue.EnqueueAsync(Job("later"), new EnqueueOptions { Delay = TimeSpan.FromSeconds(2) }, Cancellation);

        var early = await LeaseAsync();
        var delayed = (await Queue.GetStatsAsync(_queue, Cancellation)).Delayed;
        await Fixture.ElapseAsync(TimeSpan.FromSeconds(3), Cancellation);
        var late = await LeaseAsync();

        early.Should().BeEmpty();
        delayed.Should().Be(1);
        late.Should().ContainSingle().Which.Job.JobId.Should().Be("later");
    }

    [Fact]
    public async Task Lease__jobs_of_a_higher_priority__come_first()
    {
        Requires(Queue.Capabilities, QueueCapabilities.Priorities);
        await Queue.EnqueueAsync(Job("low"), new EnqueueOptions { Priority = 0 }, Cancellation);
        await Queue.EnqueueAsync(Job("high"), new EnqueueOptions { Priority = 10 }, Cancellation);
        await Queue.EnqueueAsync(Job("middle"), new EnqueueOptions { Priority = 5 }, Cancellation);

        var order = new List<string>();
        for (var index = 0; index < 3; index++)
        {
            order.Add((await LeaseAsync()).Single().Job.JobId);
        }

        order.Should().Equal("high", "middle", "low");
    }

    [Fact]
    public async Task Lease__jobs_of_one_priority__come_in_the_order_they_were_enqueued()
    {
        foreach (var id in new[] { "a", "b", "c" })
        {
            await Queue.EnqueueAsync(Job(id), null, Cancellation);
        }

        var leased = await LeaseAsync(3);

        leased.Select(job => job.Job.JobId).Should().Equal("a", "b", "c");
    }

    [Fact]
    public async Task Lease__two_fair_share_keys__alternate()
    {
        Requires(Queue.Capabilities, QueueCapabilities.FairShare);
        foreach (var id in new[] { "busy-1", "busy-2", "busy-3", "busy-4" })
        {
            await Queue.EnqueueAsync(Job(id, fairShareKey: "busy"), null, Cancellation);
        }

        foreach (var id in new[] { "quiet-1", "quiet-2" })
        {
            await Queue.EnqueueAsync(Job(id, fairShareKey: "quiet"), null, Cancellation);
        }

        var order = new List<string>();
        for (var index = 0; index < 6; index++)
        {
            order.Add((await LeaseAsync()).Single().Job.FairShareKey!);
        }

        order.Take(4).Should().BeEquivalentTo(["busy", "quiet", "busy", "quiet"], "the quiet workspace does not wait behind the whole backlog of the busy one");
        order.Take(4).Where((_, index) => index % 2 == 0).Distinct().Should().ContainSingle("the keys alternate");
        order.Skip(4).Should().Equal("busy", "busy");
    }

    [Fact]
    public async Task Lease__with_a_fair_share_key__returns_only_jobs_of_that_key()
    {
        Requires(Queue.Capabilities, QueueCapabilities.FairShare);
        await Queue.EnqueueAsync(Job("a-1", fairShareKey: "a"), null, Cancellation);
        await Queue.EnqueueAsync(Job("b-1", fairShareKey: "b"), null, Cancellation);

        var leased = await Queue.LeaseAsync(new LeaseRequest(_queue, 10, _visibility) { FairShareKey = "b" }, Cancellation);

        leased.Should().ContainSingle().Which.Job.JobId.Should().Be("b-1");
    }

    [Fact]
    public async Task Lease__fifty_concurrent_consumers__never_lease_a_job_twice()
    {
        const int Jobs = 500;
        for (var index = 0; index < Jobs; index++)
        {
            await Queue.EnqueueAsync(Job($"job-{index}"), null, Cancellation);
        }

        var seen = new ConcurrentDictionary<string, int>(StringComparer.Ordinal);
        var consumers = Enumerable.Range(0, 50).Select(_ => Task.Run(
            async () =>
            {
                while (true)
                {
                    var batch = await Queue.LeaseAsync(new LeaseRequest(_queue, 5, TimeSpan.FromMinutes(5)), Cancellation);
                    if (batch.Count == 0)
                    {
                        return;
                    }

                    foreach (var job in batch)
                    {
                        seen.AddOrUpdate(job.Job.JobId, 1, (_, count) => count + 1);
                        await Queue.CompleteAsync(job.Token, Cancellation);
                    }
                }
            },
            Cancellation));
        await Task.WhenAll(consumers);

        seen.Should().HaveCount(Jobs);
        seen.Values.Should().OnlyContain(count => count == 1);
    }

    [Fact]
    public async Task Stats__reflect_what_is_ready_leased_and_dead()
    {
        foreach (var id in new[] { "a", "b", "c", "d" })
        {
            await Queue.EnqueueAsync(Job(id), null, Cancellation);
        }

        var leased = await LeaseAsync(2);
        await Queue.DeadLetterAsync(leased[0].Token, "bad input", Cancellation);

        var stats = await Queue.GetStatsAsync(_queue, Cancellation);

        stats.Queue.Should().Be(_queue);
        stats.Ready.Should().Be(2);
        stats.Leased.Should().Be(1);
        stats.DeadLettered.Should().Be(1);
        (await Queue.GetStatsAsync(Unique("empty"), Cancellation)).Ready.Should().Be(0);
    }

    [Fact]
    public async Task Renew_complete_and_abandon__with_a_lease_that_is_not_held__fail_permanently()
    {
        await Queue.EnqueueAsync(Job("one"), null, Cancellation);
        var leased = (await LeaseAsync()).Single();
        await Queue.CompleteAsync(leased.Token, Cancellation);

        await FluentActions.Awaiting(() => Queue.RenewAsync(leased.Token, _visibility, Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => Queue.CompleteAsync(leased.Token, Cancellation)).Should().ThrowAsync<PermanentPortException>();
        await FluentActions.Awaiting(() => Queue.AbandonAsync(leased.Token, null, null, Cancellation)).Should().ThrowAsync<PermanentPortException>();
    }

    [Fact]
    public async Task WaitForWork__yields_when_a_job_arrives()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        stop.CancelAfter(TimeSpan.FromSeconds(30));
        var signals = 0;

        var listening = Task.Run(
            async () =>
            {
                await foreach (var signal in Queue.WaitForWorkAsync(_queue, stop.Token))
                {
                    signal.Queue.Should().Be(_queue);
                    Interlocked.Increment(ref signals);
                    if ((await LeaseAsync()).Count > 0)
                    {
                        return true;
                    }
                }

                return false;
            },
            stop.Token);

        await Task.Delay(TimeSpan.FromMilliseconds(50), Cancellation);
        await Queue.EnqueueAsync(Job("arrived"), null, Cancellation);

        (await listening).Should().BeTrue("the worker was told that work may have arrived, leased, and found the job");
        signals.Should().BeGreaterThan(0);
    }

    private JobEnvelope Job(string id, string? fairShareKey = null) => new()
    {
        JobId = id,
        Queue = _queue,
        JobType = "tck.job",
        FairShareKey = fairShareKey,
        Routing = new Dictionary<string, string> { ["stage"] = "parse" },
    };

    private Task<IReadOnlyList<LeasedJob>> LeaseAsync(int count = 1) => Queue.LeaseAsync(new LeaseRequest(_queue, count, _visibility), Cancellation);
}
