using System.Collections.Concurrent;
using Prism.Studio.Operate.Evaluation;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.5: the run of a set's cases: forty cases run four at a time; a restart in mid-run repeats no finished case; a cancellation stops the
/// cases still to start and those in flight.</summary>
[Trait("Category", "Unit")]
public sealed class EvaluationRunTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static List<PlannedCase> Cases(int count) =>
        [.. Enumerable.Range(1, count).Select(i => new PlannedCase(Guid.CreateVersion7(), new EvaluationCaseForm($"case-{i:00}", $"Question {i}?")))];

    private static CaseResult Passed(PlannedCase item) => new(item.Id, item.Form.Key, item.Form.Input, CaseOutcomes.Passed, []) { FinishedAt = DateTimeOffset.UnixEpoch };

    [Fact]
    public async Task Forty_cases_run_four_at_a_time_and_each_is_recorded_once()
    {
        var cases = Cases(40);
        var running = 0;
        var most = 0;
        var recorded = new ConcurrentBag<Guid>();

        var ran = await EvaluationExecution.RunAsync(cases, new HashSet<Guid>(), async (item, token) =>
            {
                var now = Interlocked.Increment(ref running);
                InterlockedMax(ref most, now);
                await Task.Delay(15, token);
                Interlocked.Decrement(ref running);
                return Passed(item);
            },
            (result, _) =>
            {
                recorded.Add(result.Case);
                return Task.CompletedTask;
            },
            _ => ValueTask.FromResult(false), EvaluationExecution.MaxConcurrency, Ct);

        ran.Should().Be(40);
        most.Should().Be(4, "four cases of a workspace run at once, never more");
        recorded.Should().OnlyHaveUniqueItems().And.HaveCount(40);
        recorded.Should().BeEquivalentTo(cases.Select(c => c.Id));
    }

    [Fact]
    public async Task A_restart_in_mid_run_repeats_no_finished_case()
    {
        var cases = Cases(40);
        var store = new ConcurrentDictionary<Guid, CaseResult>();
        var runs = new ConcurrentDictionary<Guid, int>();
        using var crash = CancellationTokenSource.CreateLinkedTokenSource(Ct);

        // The first attempt: the host stops after twelve cases have finished, with others in flight.
        var first = () => EvaluationExecution.RunAsync(cases, new HashSet<Guid>(), async (item, token) =>
            {
                runs.AddOrUpdate(item.Id, 1, (_, n) => n + 1);
                await Task.Delay(10, token);
                return Passed(item);
            },
            async (result, _) =>
            {
                store.TryAdd(result.Case, result);
                if (store.Count >= 12)
                {
                    await crash.CancelAsync();
                }
            },
            _ => ValueTask.FromResult(false), 4, crash.Token);
        await first.Should().ThrowAsync<OperationCanceledException>();
        var finishedBefore = store.Keys.ToHashSet();
        finishedBefore.Count.Should().BeInRange(12, 16);

        // The second attempt reads what finished and runs only the rest.
        var again = new ConcurrentBag<Guid>();
        var ran = await EvaluationExecution.RunAsync(cases, finishedBefore, async (item, token) =>
            {
                again.Add(item.Id);
                runs.AddOrUpdate(item.Id, 1, (_, n) => n + 1);
                await Task.Delay(1, token);
                return Passed(item);
            },
            (result, _) =>
            {
                store.TryAdd(result.Case, result).Should().BeTrue("a case is recorded once");
                return Task.CompletedTask;
            },
            _ => ValueTask.FromResult(false), 4, Ct);

        again.Should().NotIntersectWith(finishedBefore, "a finished case is not run again");
        ran.Should().Be(40 - finishedBefore.Count);
        store.Keys.Should().BeEquivalentTo(cases.Select(c => c.Id));
        runs.Where(r => finishedBefore.Contains(r.Key)).Should().OnlyContain(r => r.Value == 1);
    }

    [Fact]
    public async Task A_cancellation_stops_the_rest_and_the_cases_in_flight()
    {
        var cases = Cases(40);
        var cancelled = false;
        var started = new ConcurrentBag<Guid>();
        var stopped = 0;
        var recorded = new ConcurrentBag<Guid>();

        var ran = await EvaluationExecution.RunAsync(cases, new HashSet<Guid>(), async (item, token) =>
            {
                started.Add(item.Id);
                if (started.Count == 8)
                {
                    // Asked while this case and three others are in flight.
                    Volatile.Write(ref cancelled, true);
                }

                try
                {
                    await Task.Delay(started.Count >= 5 ? TimeSpan.FromSeconds(30) : TimeSpan.FromMilliseconds(5), token);
                }
                catch (OperationCanceledException)
                {
                    Interlocked.Increment(ref stopped);
                    throw;
                }

                return Passed(item);
            },
            (result, _) =>
            {
                recorded.Add(result.Case);
                return Task.CompletedTask;
            },
            _ => ValueTask.FromResult(Volatile.Read(ref cancelled)), 4, Ct, watchEvery: TimeSpan.FromMilliseconds(20));

        started.Count.Should().BeLessThan(13, "no case starts once the cancellation is seen");
        stopped.Should().BeGreaterThan(0, "the cases in flight are stopped, not waited for");
        ran.Should().Be(recorded.Count).And.BeLessThan(8);
        recorded.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task A_run_already_finished_runs_nothing()
    {
        var cases = Cases(3);
        var ran = await EvaluationExecution.RunAsync(cases, cases.Select(c => c.Id).ToHashSet(), (_, _) => throw new InvalidOperationException("not run"),
            (_, _) => Task.CompletedTask, _ => ValueTask.FromResult(false), 4, Ct);
        ran.Should().Be(0);
    }

    private static void InterlockedMax(ref int target, int value)
    {
        int seen;
        do
        {
            seen = Volatile.Read(ref target);
            if (value <= seen)
            {
                return;
            }
        }
        while (Interlocked.CompareExchange(ref target, value, seen) != seen);
    }
}
