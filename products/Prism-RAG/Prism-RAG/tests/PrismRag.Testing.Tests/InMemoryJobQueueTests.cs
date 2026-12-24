using Microsoft.Extensions.Time.Testing;
using PrismRag.Abstractions.Messaging;
using PrismRag.Testing.Plugins;

namespace PrismRag.Testing.Tests;

/// <summary>The in-memory job queue of the API test host, where its timing differs from the queues it stands in for.</summary>
[Trait("Category", "Unit")]
public sealed class InMemoryJobQueueTests
{
    private static readonly LeaseRequest _request = new("connectors", 1, TimeSpan.FromMinutes(5));

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    // D-R1-68: the retry of a job falls due at an instant that is not a whole millisecond; a timer that fired before it woke
    // the workers to nothing, and nothing woke them again.
    [Fact]
    public async Task A_job_given_back_with_a_delay__wakes_the_workers_once_it_is_due__although_the_timer_fires_early()
    {
        var time = new EarlyTimers();
        var queue = new InMemoryJobQueue(time);
        await queue.EnqueueAsync(new JobEnvelope { JobId = "prune-1", Queue = "connectors", JobType = "connectors.prune" }, null, Cancellation);
        var leased = (await queue.LeaseAsync(_request, Cancellation)).Should().ContainSingle().Subject;
        using var listening = CancellationTokenSource.CreateLinkedTokenSource(Cancellation);
        await using var signals = queue.WaitForWorkAsync("connectors", listening.Token).GetAsyncEnumerator(listening.Token);
        (await signals.MoveNextAsync()).Should().BeTrue("work that came before the listening is signalled");

        await queue.AbandonAsync(leased.Token, TimeSpan.FromMilliseconds(4823.7), "The listing was cut off.", Cancellation);
        (await signals.MoveNextAsync()).Should().BeTrue("a job given back is signalled at once");
        (await queue.LeaseAsync(_request, Cancellation)).Should().BeEmpty("the job is not due yet");

        time.Advance(TimeSpan.FromMilliseconds(4823));
        var woken = signals.MoveNextAsync().AsTask();
        if (woken.IsCompleted)
        {
            (await woken).Should().BeTrue();
            (await queue.LeaseAsync(_request, Cancellation)).Should().BeEmpty("the job is not due yet");
            woken = signals.MoveNextAsync().AsTask();
        }

        time.Advance(TimeSpan.FromMilliseconds(1));

        var due = await Task.WhenAny(woken, Task.Delay(TimeSpan.FromSeconds(10), Cancellation)) == woken;
        if (!due)
        {
            // The wait is ended before the enumerator is disposed of, which it may not be while a wait is pending.
            await listening.CancelAsync();
            await woken.ContinueWith(_ => { }, Cancellation, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        due.Should().BeTrue("the job fell due, and its workers are woken");
        (await queue.LeaseAsync(_request, Cancellation)).Should().ContainSingle().Which.Job.JobId.Should().Be("prune-1");
    }

    // A clock whose timers fire up to a millisecond before the instant asked for, as the system's may.
    private sealed class EarlyTimers : TimeProvider
    {
        private readonly FakeTimeProvider _time = new();

        public override long TimestampFrequency => _time.TimestampFrequency;

        public void Advance(TimeSpan duration) => _time.Advance(duration);

        public override DateTimeOffset GetUtcNow() => _time.GetUtcNow();

        public override long GetTimestamp() => _time.GetTimestamp();

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
            new EarlyTimer(_time.CreateTimer(callback, state, Early(dueTime), period));

        private static TimeSpan Early(TimeSpan dueTime) =>
            dueTime == Timeout.InfiniteTimeSpan ? dueTime : TimeSpan.FromMilliseconds(Math.Max(1, Math.Floor(dueTime.TotalMilliseconds) - 1));

        private sealed class EarlyTimer(ITimer timer) : ITimer
        {
            public bool Change(TimeSpan dueTime, TimeSpan period) => timer.Change(Early(dueTime), period);

            public void Dispose() => timer.Dispose();

            public ValueTask DisposeAsync() => timer.DisposeAsync();
        }
    }
}
