using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Tools.Pipeline;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.3: the concurrency gate of a run (design 06, section 4.4; design 04, section 9.3). A call of a parallel-safe tool takes one of
/// the run's <c>MaxParallelToolCalls</c> slots; any other takes every slot and runs alone. The gate is shared by the calls of one run, not by
/// two runs, and is dropped when its last call leaves.</summary>
[Trait("Category", "Unit")]
public sealed class ConcurrencyGateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Parallel_safe_calls_share_the_slots_and_the_next_waits_for_one()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var run = RunId.New(TimeProvider.System);
        await using var first = await ConcurrencyGate.EnterAsync(services, run, 2, alone: false, Ct);
        await using var second = await ConcurrencyGate.EnterAsync(services, run, 2, alone: false, Ct);

        var third = ConcurrencyGate.EnterAsync(services, run, 2, alone: false, Ct).AsTask();
        third.IsCompleted.Should().BeFalse("both slots are held");
        await first.DisposeAsync();
        await using var entered = await third.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        entered.Gate.Should().BeSameAs(second.Gate);
    }

    [Fact]
    public async Task A_call_that_is_not_parallel_safe_runs_alone()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var run = RunId.New(TimeProvider.System);
        var safe = await ConcurrencyGate.EnterAsync(services, run, 3, alone: false, Ct);

        var alone = ConcurrencyGate.EnterAsync(services, run, 3, alone: true, Ct).AsTask();
        alone.IsCompleted.Should().BeFalse("it waits until no other call runs");
        await safe.DisposeAsync();
        var lease = await alone.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        lease.Gate.Free.Should().Be(0, "it holds every slot");

        var next = ConcurrencyGate.EnterAsync(services, run, 3, alone: false, Ct).AsTask();
        next.IsCompleted.Should().BeFalse("no call runs beside it");
        await lease.DisposeAsync();
        await using var after = await next.WaitAsync(TimeSpan.FromSeconds(30), Ct);
    }

    [Fact]
    public async Task Two_runs_do_not_share_a_gate_and_a_gate_is_dropped_when_its_last_call_leaves()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var (a, b) = (RunId.New(TimeProvider.System), RunId.New(TimeProvider.System));
        await using (var one = await ConcurrencyGate.EnterAsync(services, a, 1, alone: true, Ct))
        {
            await using var other = await ConcurrencyGate.EnterAsync(services, b, 1, alone: true, Ct);
            other.Gate.Should().NotBeSameAs(one.Gate);
            ConcurrencyGate.Current(services, a).Should().BeSameAs(one.Gate);
        }

        ConcurrencyGate.Current(services, a).Should().BeNull();
    }

    [Fact]
    public async Task A_wait_that_is_cancelled_gives_back_what_it_took()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        var run = RunId.New(TimeProvider.System);
        var held = await ConcurrencyGate.EnterAsync(services, run, 2, alone: false, Ct);
        using var cancel = new CancellationTokenSource();

        var alone = ConcurrencyGate.EnterAsync(services, run, 2, alone: true, cancel.Token).AsTask();
        await cancel.CancelAsync();
        await alone.Invoking(t => t).Should().ThrowAsync<OperationCanceledException>();

        held.Gate.Free.Should().Be(1, "the slot the cancelled wait took is given back");
        await held.DisposeAsync();
        ConcurrencyGate.Current(services, run).Should().BeNull();
    }

    [Fact]
    public async Task A_gate_keeps_at_least_one_slot()
    {
        var services = new ServiceCollection().BuildServiceProvider();
        await using var lease = await ConcurrencyGate.EnterAsync(services, RunId.New(TimeProvider.System), 0, alone: false, Ct);

        lease.Gate.Slots.Should().Be(1);
    }
}
