using System.Collections.Concurrent;
using Microsoft.Extensions.AI;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.11: parallel tool calls (design 04, section 9.3; design 06, section 4.4; AGT-8). The calls of one response to parallel-safe
/// tools overlap in time, no more of them than <c>MaxParallelToolCalls</c>; a call to a tool that is not parallel-safe runs alone, in the order
/// the model gave; the results return in the order of the calls. On both paths.</summary>
[Trait("Category", "Component")]
public sealed class ParallelToolCallTests
{
    public static TheoryData<bool> Paths => [false, true];

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task Safe_calls_overlap_in_time_up_to_the_limit(bool streaming)
    {
        var inFlight = 0;
        var most = 0;
        var together = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lookup = AIFunctionFactory.Create(async (string n) =>
        {
            var now = Interlocked.Increment(ref inFlight);
            InterlockedMax(ref most, now);
            if (now >= 2)
            {
                together.TrySetResult();
            }

            // A call waits until two run together; were they run one at a time, the first would wait here until the test gave up.
            await together.Task.WaitAsync(TimeSpan.FromSeconds(20));
            await Task.Yield();
            Interlocked.Decrement(ref inFlight);
            return "found " + n;
        }, "lookup", "Looks an order up.");
        await using var rig = await RigAsync([Calls(("lookup", "1"), ("lookup", "2"), ("lookup", "3"), ("lookup", "4")), ScriptedSteps.Answer("Done.")],
            a => a.AddTool(lookup, ToolRisk.ReadOnly).WithLimits(l => l with { MaxParallelToolCalls = 2 }));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor, streaming: streaming);

        most.Should().Be(2, "two calls ran at once, and never more than the limit");
        (await rig.StepAsync(cursor, 0))!.Calls.Should().OnlyContain(c => c.State == Prism.Agents.Storage.ToolCallState.Completed);
        rig.Model.Requests[0].Options!.AllowMultipleToolCalls.Should().BeTrue("the model is asked for several calls where it can make them");
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task An_unsafe_call_runs_alone_in_the_order_the_model_gave(bool streaming)
    {
        var log = new ConcurrentQueue<string>();
        AIFunction Logging(string name) => AIFunctionFactory.Create(async (string n) =>
        {
            log.Enqueue("start:" + name + n);
            await Task.Yield();
            log.Enqueue("end:" + name + n);
            return "ok";
        }, name, "A tool.");
        await using var rig = await RigAsync([Calls(("look", "1"), ("look", "2"), ("change", "3"), ("look", "4")), ScriptedSteps.Answer("Done.")],
            a => a.AddTool(Logging("look"), ToolRisk.ReadOnly).AddTool(Logging("change"), ToolRisk.StateChanging));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor, streaming: streaming);

        var order = log.ToList();
        order.IndexOf("start:change3").Should().BeGreaterThan(Math.Max(order.IndexOf("end:look1"), order.IndexOf("end:look2")), "the unsafe call waits for every call before it");
        order.IndexOf("start:look4").Should().BeGreaterThan(order.IndexOf("end:change3"), "and every call after it waits for it");
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task Results_return_in_the_order_of_the_calls(bool streaming)
    {
        var secondDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = AIFunctionFactory.Create(async () =>
        {
            await secondDone.Task.WaitAsync(TimeSpan.FromSeconds(20));
            return "slow";
        }, "slow", "Slow.");
        var fast = AIFunctionFactory.Create(() =>
        {
            secondDone.TrySetResult();
            return "fast";
        }, "fast", "Fast.");
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("slow", null, "c1"), ("fast", null, "c2")), ScriptedSteps.Answer("Done.")],
            a => a.AddTool(slow, ToolRisk.ReadOnly).AddTool(fast, ToolRisk.ReadOnly));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor, streaming: streaming);

        var results = (await rig.HistoryAsync(cursor)).SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(r => r.CallId).ToList();
        results.Should().Equal("c1", "c2");
        var sent = rig.Model.Requests[1].Messages.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Select(r => r.Result?.ToString() ?? string.Empty).ToList();
        (sent[0].Contains("slow", StringComparison.Ordinal), sent[1].Contains("fast", StringComparison.Ordinal)).Should().Be((true, true), "the model reads each result beside its call");
    }

    [Fact]
    public async Task With_one_call_at_a_time_the_calls_run_in_order_and_the_model_is_asked_for_one()
    {
        var log = new ConcurrentQueue<string>();
        var lookup = AIFunctionFactory.Create((string n) =>
        {
            log.Enqueue(n);
            return "found " + n;
        }, "lookup", "Looks an order up.");
        await using var rig = await RigAsync([Calls(("lookup", "1"), ("lookup", "2")), ScriptedSteps.Answer("Done.")],
            a => a.AddTool(lookup, ToolRisk.ReadOnly).WithLimits(l => l with { MaxParallelToolCalls = 1 }));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        log.Should().Equal("1", "2");
        rig.Model.Requests[0].Options!.AllowMultipleToolCalls.Should().BeFalse();
    }

    private static Prism.Gateway.Testing.ScriptedResponse Calls(params (string Tool, string N)[] calls) =>
        ScriptedSteps.ToolCalls([.. calls.Select((c, i) => (c.Tool, (object?)new { n = c.N }, (string?)("c" + (i + 1))))]);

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
