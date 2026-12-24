using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tools;
using Prism.Agents.Tools.Pipeline;
using static Prism.Agents.Tests.Runtime.Steppers;
using static Prism.Agents.Tests.ToolCalls.ExecutionRigs;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.3: the time limit and the retry of a call (design 06, section 4.2; TOOL-4, STA-15). A call past its limit is cancelled and the
/// model is told the limit; a tool that ignores the cancellation is abandoned after the grace. A transient failure of a tool that may be
/// retried is retried with backoff, a bounded number of times; a tool that changes state and does not say it may be retried is not, and a
/// permanent failure is not.</summary>
[Trait("Category", "Component")]
public sealed class ToolTimeoutAndRetryTests
{
    private static readonly ToolRetryPolicy Immediate = new(3, TimeSpan.Zero, TimeSpan.Zero);

    [Fact]
    public async Task A_call_past_its_timeout_is_cancelled_and_reported_with_its_limit()
    {
        var slow = new WaitingTool("slow_lookup");
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("slow_lookup", null, "c1"), ScriptedSteps.Answer("It timed out.")],
            a => a.AddTool(slow, ToolRisk.ReadOnly, o => o.Timeout = TimeSpan.FromSeconds(2)));
        var cursor = await rig.StartAsync();

        var advance = rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        await slow.Called.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        rig.Host.Time.Advance(TimeSpan.FromSeconds(3));
        (await advance.WaitAsync(TimeSpan.FromSeconds(30), Ct)).Should().BeOfType<StepOutcome.Continue>();

        slow.Cancelled.Task.IsCompleted.Should().BeTrue("the tool's token is cancelled at its limit");
        slow.Calls.Should().Be(1, "a call that timed out is not retried, even for a read-only tool");
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.State, call.ErrorCode).Should().Be((ToolCallState.Failed, AgentErrorCodes.ToolFailed));
        call.Result!.Value.GetString().Should().Be("The tool 'slow_lookup' did not answer within its time limit of 2 seconds, and it was stopped.");
    }

    [Fact]
    public async Task A_tool_that_ignores_its_cancellation_is_abandoned_after_the_grace()
    {
        var stubborn = new WaitingTool("stubborn", ignoresCancellation: true);
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("stubborn", null, "c1"), ScriptedSteps.Answer("It timed out.")],
            a => a.AddTool(stubborn, ToolRisk.ReadOnly, o => o.Timeout = TimeSpan.FromSeconds(2)));
        var cursor = await rig.StartAsync();

        var advance = rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        await stubborn.Called.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        rig.Host.Time.Advance(TimeSpan.FromSeconds(3));
        await stubborn.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        advance.IsCompleted.Should().BeFalse("the tool is given the grace to stop");
        rig.Host.Time.Advance(ToolTimeout.Grace);
        (await advance.WaitAsync(TimeSpan.FromSeconds(30), Ct)).Should().BeOfType<StepOutcome.Continue>();

        (await rig.StepAsync(cursor, 0))!.Calls.Single().Result!.Value.GetString().Should().Contain("did not answer within its time limit of 2 seconds");
    }

    [Fact]
    public async Task The_deployments_default_applies_to_a_tool_that_sets_no_timeout()
    {
        var slow = new WaitingTool("slow_lookup");
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("slow_lookup", null, "c1"), ScriptedSteps.Answer("It timed out.")],
            a => a.AddTool(slow, ToolRisk.ReadOnly), h => h.WithOptions(o => o.Tools.DefaultTimeout = TimeSpan.FromSeconds(5)));
        var cursor = await rig.StartAsync();

        var advance = rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        await slow.Called.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        rig.Host.Time.Advance(TimeSpan.FromSeconds(6));
        await advance.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        (await rig.StepAsync(cursor, 0))!.Calls.Single().Result!.Value.GetString().Should().Contain("time limit of 5 seconds");
    }

    [Fact]
    public async Task A_transient_failure_of_an_idempotent_tool_is_retried()
    {
        await using var rig = await ToolRigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")],
            find: o => o.Retry = Immediate);
        rig.Find.Fails(new HttpRequestException("the order service is restarting"), times: 2);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        rig.Find.Calls.Should().HaveCount(3);
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.State, call.Attempts).Should().Be((ToolCallState.Completed, 1), "the pipeline's attempts are one attempt of the journal");
        (await rig.ResultTextAsync(cursor, "c1")).Should().Be("order 42: shipped on Monday");
    }

    [Fact]
    public async Task A_read_only_tool_is_retried_by_default_with_backoff()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")]);
        rig.Find.Fails(new TimeoutException("the order service did not answer"), times: 1);
        var cursor = await rig.StartAsync();

        var advance = rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct).AsTask();
        for (var i = 0; i < 3000 && !advance.IsCompleted; i++)
        {
            await Task.Delay(10, Ct);
            rig.Host.Time.Advance(TimeSpan.FromMilliseconds(100));
        }

        await advance.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        rig.Find.Calls.Should().HaveCount(2, "a read-only tool is retried by default");
        (rig.Find.Calls[1].At - rig.Find.Calls[0].At).Should().BeGreaterThanOrEqualTo(ToolRetryPolicy.ReadOnlyDefault.BaseDelay, "the second attempt waits for the backoff");
    }

    [Fact]
    public async Task A_tool_that_changes_state_is_never_retried_unless_its_author_says_so()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("It failed.")]);
        rig.Refund.Fails(new HttpRequestException("the payment service is restarting"), times: 1);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        rig.Refund.Calls.Should().HaveCount(1, "a retry of a tool that changes state is a repeat");
        (await rig.StepAsync(cursor, 0))!.Calls.Single().State.Should().Be(ToolCallState.Failed);
    }

    [Fact]
    public async Task A_tool_that_changes_state_and_says_it_may_be_retried_is_retried()
    {
        await using var rig = await ToolRigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")],
            refund: o => o.Retry = Immediate);
        rig.Refund.Fails(new ToolTransientException("The payment service is busy."), times: 1);
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        rig.Refund.Calls.Should().HaveCount(2);
        rig.Refund.Calls.Select(c => c.Arguments["number"]?.ToString()).Should().AllBe("42");
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();
        (call.State, call.Attempts).Should().Be((ToolCallState.Completed, 1), "every attempt of the pipeline is the same call of the journal, under one start");
    }

    [Fact]
    public async Task A_permanent_failure_is_not_retried()
    {
        await using var rig = await ToolRigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("It failed.")],
            find: o => o.Retry = Immediate);
        rig.Find.Fails(new InvalidOperationException("the order number is malformed"));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        rig.Find.Calls.Should().HaveCount(1);
    }

    [Theory]
    [InlineData(5, 5)]
    [InlineData(50, ToolRetrier.MaxAttemptsCeiling)]
    [InlineData(0, 1)]
    public async Task The_retry_count_is_bounded(int attempts, int expected)
    {
        await using var rig = await ToolRigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("It failed.")],
            find: o => o.Retry = new ToolRetryPolicy(attempts, TimeSpan.Zero, TimeSpan.Zero));
        rig.Find.Fails(new ToolTransientException("The order service is busy."));
        var cursor = await rig.StartAsync();

        await rig.RunAsync(cursor);

        rig.Find.Calls.Should().HaveCount(expected);
        (await rig.ResultTextAsync(cursor, "c1")).Should().Be("The order service is busy.", "the last failure is told to the model");
    }

    [Fact]
    public void A_tools_limit_is_its_own_or_the_deployments_default()
    {
        var descriptor = new ToolDescriptor { Name = "t", Description = "d", ParameterSchema = System.Text.Json.JsonElement.Parse("{}"), Risk = ToolRisk.ReadOnly };

        ToolTimeout.For(descriptor, TimeSpan.FromSeconds(30)).Should().Be(TimeSpan.FromSeconds(30));
        ToolTimeout.For(descriptor with { Timeout = TimeSpan.FromSeconds(7) }, TimeSpan.FromSeconds(30)).Should().Be(TimeSpan.FromSeconds(7));
        ToolTimeout.For(descriptor with { Timeout = TimeSpan.Zero }, TimeSpan.FromSeconds(30)).Should().Be(TimeSpan.FromSeconds(30));
        ToolTimeout.For(null, TimeSpan.Zero).Should().Be(ToolTimeout.DescriptorDefault);
    }

    [Fact]
    public void The_backoff_doubles_up_to_its_ceiling()
    {
        var policy = new ToolRetryPolicy(6, TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(3));

        Enumerable.Range(1, 5).Select(n => ToolRetrier.Delay(policy, n)).Should()
            .Equal(TimeSpan.FromMilliseconds(500), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2), TimeSpan.FromSeconds(3), TimeSpan.FromSeconds(3));
        ToolRetrier.Delay(policy with { MaxDelay = TimeSpan.Zero }, 3).Should().Be(TimeSpan.FromMilliseconds(500), "a ceiling below the base is the base");
        ToolRetrier.Delay(ToolRetryPolicy.None, 1).Should().Be(TimeSpan.Zero);
    }

    [Fact]
    public void What_is_transient_is_the_designs_list()
    {
        ToolRetrier.IsTransient(new ToolTransientException("busy")).Should().BeTrue();
        ToolRetrier.IsTransient(new HttpRequestException("reset")).Should().BeTrue();
        ToolRetrier.IsTransient(new TimeoutException("slow")).Should().BeTrue();
        ToolRetrier.IsTransient(new TransientPortException("down")).Should().BeTrue();
        ToolRetrier.IsTransient(new PermanentPortException("gone")).Should().BeFalse();
        ToolRetrier.IsTransient(new ToolException("declined")).Should().BeFalse();
        ToolRetrier.IsTransient(new InvalidOperationException("bug")).Should().BeFalse();
        ToolRetrier.IsTransient(new ToolTimedOutException(TimeSpan.FromSeconds(1))).Should().BeFalse("an abandoned attempt may still run");
    }

    [Fact]
    public async Task The_retrier_waits_on_its_clock_between_attempts()
    {
        var time = new FakeTimeProvider();
        var attempts = new System.Collections.Concurrent.ConcurrentQueue<DateTimeOffset>();
        var run = ToolRetrier.RunAsync((n, _) =>
        {
            attempts.Enqueue(time.GetUtcNow());
            return n < 3 ? throw new TimeoutException("slow") : ValueTask.FromResult<object?>("done");
        }, new ToolRetryPolicy(3, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10)), time, null, Ct).AsTask();

        attempts.Should().ContainSingle("the second attempt waits on the clock");
        for (var i = 0; i < 3000 && !run.IsCompleted; i++)
        {
            time.Advance(TimeSpan.FromMilliseconds(250));
            await Task.Delay(1, Ct);
        }

        (await run.WaitAsync(TimeSpan.FromSeconds(30), Ct)).Should().Be("done");
        var at = attempts.ToArray();
        at.Should().HaveCount(3);
        (at[1] - at[0]).Should().Be(TimeSpan.FromSeconds(1));
        (at[2] - at[1]).Should().BeGreaterThanOrEqualTo(TimeSpan.FromSeconds(2), "the wait doubles");
    }
}
