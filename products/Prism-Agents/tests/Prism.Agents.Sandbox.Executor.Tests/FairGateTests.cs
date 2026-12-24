using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Prism.Agents.Sandbox.Executor.Tests;

/// <summary>WP-6.6: the executor's capacity (design 10, section 9): a bound on sandboxes in use, a queue fair between callers, and "busy" when the
/// queue is full or the wait runs out; and the comparison of tokens.</summary>
[Trait("Category", "Unit")]
public sealed class FairGateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_released_place_goes_to_the_next_caller_in_turn()
    {
        var gate = new FairGate(1, 10, TimeSpan.FromMinutes(1), TimeProvider.System);
        var held = (await gate.EnterAsync("a", Ct))!;
        var order = new List<string>();
        var waiters = new[] { "a", "a", "b" }.Select(async caller =>
        {
            var place = await gate.EnterAsync(caller, Ct);
            lock (order)
            {
                order.Add(caller);
            }

            return place!;
        }).ToList();
        gate.Waiting.Should().Be(3);

        held.Dispose();
        for (var i = 0; i < 3; i++)
        {
            var granted = await Task.WhenAny(waiters);
            waiters.Remove(granted);
            (await granted).Dispose();
        }

        order.Should().Equal("a", "b", "a");
        (gate.InUse, gate.Waiting).Should().Be((0, 0));
    }

    [Fact]
    public async Task A_full_queue_and_a_wait_that_runs_out_are_busy()
    {
        var time = new FakeTimeProvider();
        var gate = new FairGate(1, 1, TimeSpan.FromSeconds(10), time);
        using var held = await gate.EnterAsync("a", Ct);
        var waiting = gate.EnterAsync("b", Ct).AsTask();
        (await gate.EnterAsync("c", Ct)).Should().BeNull("the queue is full");
        time.Advance(TimeSpan.FromSeconds(11));
        (await waiting).Should().BeNull("the wait ran out");
        (gate.InUse, gate.Waiting).Should().Be((1, 0));
    }

    [Fact]
    public async Task A_cancelled_wait_leaves_the_queue_and_a_place_is_given_back_once()
    {
        var gate = new FairGate(1, 4, TimeSpan.FromMinutes(1), TimeProvider.System);
        var held = (await gate.EnterAsync("a", Ct))!;
        using var cancel = new CancellationTokenSource();
        var waiting = gate.EnterAsync("b", cancel.Token).AsTask();
        await cancel.CancelAsync();
        await FluentActions.Awaiting(() => waiting).Should().ThrowAsync<OperationCanceledException>();
        gate.Waiting.Should().Be(0);
        held.Dispose();
        held.Dispose();
        gate.InUse.Should().Be(0);
    }

    [Fact]
    public void A_token_is_matched_to_its_caller_and_nothing_else_is()
    {
        var options = new ExecutorOptions
        {
            Callers = [new() { Name = "runtime-a", Token = ExecutorHost.TokenA }, new() { Name = "runtime-b", Token = ExecutorHost.TokenB }],
        };
        var production = new Environment("Production");
        string? Caller(string? header)
        {
            var context = new DefaultHttpContext();
            if (header is not null)
            {
                context.Request.Headers.Authorization = header;
            }

            return ExecutorEndpoints.Authenticate(context, options, production);
        }

        Caller("Bearer " + ExecutorHost.TokenB).Should().Be("runtime-b");
        Caller("Bearer " + ExecutorHost.TokenA).Should().Be("runtime-a");
        Caller(null).Should().BeNull();
        Caller("Bearer ").Should().BeNull();
        Caller("Basic " + ExecutorHost.TokenA).Should().BeNull();
        Caller("Bearer " + ExecutorHost.TokenA.ToUpperInvariant()).Should().BeNull();
        ExecutorEndpoints.Authenticate(new DefaultHttpContext(), new ExecutorOptions(), production).Should().BeNull("outside Development no caller means nobody");
        ExecutorEndpoints.Authenticate(new DefaultHttpContext(), new ExecutorOptions(), new Environment("Development")).Should().Be(ExecutorEndpoints.DevelopmentCaller);
    }

    private sealed class Environment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "executor";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = null!;
    }
}
