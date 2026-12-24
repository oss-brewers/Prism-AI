using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Prism.Agents.Approvals;
using Prism.Agents.Configuration;
using Prism.Agents.Guardrails;

namespace Prism.Agents.Tests.Guardrails;

/// <summary>WP-2.8: the runner of a stage of guardrails (design 06, section 9; SEC-9): a guardrail that throws before it answers, or answers
/// nothing, blocks with <c>guardrail.unavailable</c>; a cancellation of the stage is not a verdict; and the stage stops at the first block or
/// escalation.</summary>
[Trait("Category", "Unit")]
public sealed class GuardrailRunnerTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static readonly GuardrailRunner Runner = new(new FakeTimeProvider(), TimeSpan.FromSeconds(10), NullLogger.Instance);

    private static ValueTask<GuardrailOutcome<string>> RunAsync(params (string Id, Func<string, CancellationToken, ValueTask<GuardrailVerdict>> Check)[] guardrails) =>
        Runner.RunAsync(GuardrailStage.Output, guardrails, "text", static (_, replacement) => replacement.GetString()!, Ct);

    [Fact]
    public async Task A_guardrail_that_throws_before_it_answers_or_answers_nothing_blocks()
    {
        var thrown = await RunAsync(("sync", (_, _) => throw new InvalidOperationException("boom")));
        var nothing = await RunAsync(("null", (_, _) => ValueTask.FromResult<GuardrailVerdict>(null!)));

        foreach (var outcome in new[] { thrown, nothing })
        {
            outcome.Passed.Should().BeFalse();
            (outcome.Stop!.Verdict, outcome.Stop.Failed, outcome.Stop.Code).Should().Be(("block", true, AgentErrorCodes.GuardrailUnavailable));
        }

        thrown.Stop!.Reason.Should().Be("The guardrail 'sync' could not be evaluated.");
    }

    [Fact]
    public async Task The_stage_stops_at_the_first_escalation_and_keeps_every_change_before_it()
    {
        var after = false;
        ValueTask<GuardrailVerdict> Never(string text, CancellationToken ct)
        {
            after = true;
            return ValueTask.FromResult(GuardrailVerdict.Allowed);
        }

        var outcome = await RunAsync(
            ("change", (_, _) => ValueTask.FromResult<GuardrailVerdict>(new GuardrailVerdict.Change(JsonSerializer.SerializeToElement("changed"), "why"))),
            ("escalate", (text, _) => ValueTask.FromResult<GuardrailVerdict>(new GuardrailVerdict.Escalate("look at " + text))),
            ("never", Never));

        (outcome.Context, outcome.Stop!.Verdict, outcome.Stop.Reason, outcome.Stop.Code).Should().Be(("changed", "escalate", "look at changed", AgentErrorCodes.GuardrailBlocked));
        outcome.Notes.Select(n => n.Verdict).Should().Equal("change", "escalate");
        after.Should().BeFalse();
    }

    [Fact]
    public async Task A_cancellation_of_the_stage_is_not_a_verdict()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        var run = async () => await Runner.RunAsync(GuardrailStage.Input, [("cancelled", (_, ct) => ValueTask.FromCanceled<GuardrailVerdict>(ct))], "text",
            static (c, _) => c, cancel.Token);

        await run.Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task A_guardrail_that_does_not_answer_in_time_blocks_and_is_told_to_stop()
    {
        var time = new FakeTimeProvider();
        var runner = new GuardrailRunner(time, TimeSpan.FromSeconds(10), NullLogger.Instance);
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async ValueTask<GuardrailVerdict> Slow(string text, CancellationToken ct)
        {
            using var registration = ct.Register(() => stopped.TrySetResult());
            asked.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return GuardrailVerdict.Allowed;
        }

        var running = runner.RunAsync(GuardrailStage.ToolCall, [("slow", Slow)], "text", static (c, _) => c, Ct).AsTask();
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        time.Advance(TimeSpan.FromSeconds(10));
        var outcome = await running.WaitAsync(TimeSpan.FromSeconds(30), Ct);

        (outcome.Stop!.Verdict, outcome.Stop.Failed, outcome.Stop.Code, outcome.Stop.Reason).Should()
            .Be(("block", true, AgentErrorCodes.GuardrailUnavailable, "The guardrail 'slow' did not answer in time."));
        await stopped.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
    }

    [Fact]
    public async Task A_guardrail_that_fails_after_it_began_or_with_a_cancellation_of_its_own_blocks()
    {
        static async ValueTask<GuardrailVerdict> Later(string text, CancellationToken ct)
        {
            await Task.Yield();
            throw new HttpRequestException("secret-model.internal refused");
        }

        static async ValueTask<GuardrailVerdict> OwnTimeoutLater(string text, CancellationToken ct)
        {
            await Task.Yield();
            throw new TaskCanceledException("the guardrail's own client timed out");
        }

        var later = await RunAsync(("later", Later));
        var ownTimeout = await RunAsync(("own", (_, _) => throw new OperationCanceledException("the guardrail's own client timed out")));
        var ownTimeoutLater = await RunAsync(("own-later", OwnTimeoutLater));

        foreach (var (outcome, id) in new[] { (later, "later"), (ownTimeout, "own"), (ownTimeoutLater, "own-later") })
        {
            (outcome.Stop!.Verdict, outcome.Stop.Failed, outcome.Stop.Code, outcome.Stop.Reason).Should()
                .Be(("block", true, AgentErrorCodes.GuardrailUnavailable, $"The guardrail '{id}' could not be evaluated."), "a cancellation that is not the stage's is a failure");
        }
    }

    [Fact]
    public async Task A_guardrail_that_fails_while_the_stage_is_cancelled_still_lets_nothing_through()
    {
        using var cancel = new CancellationTokenSource();
        await cancel.CancelAsync();

        var outcome = await Runner.RunAsync(GuardrailStage.Output, [("broken", (_, _) => throw new InvalidOperationException("boom"))], "text", static (c, _) => c, cancel.Token);

        (outcome.Passed, outcome.Stop!.Failed).Should().Be((false, true));
    }

    [Fact]
    public async Task A_cancellation_of_the_stage_while_a_guardrail_works_is_not_a_verdict_even_when_it_then_answers()
    {
        using var cancel = new CancellationTokenSource();
        var asked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var answer = new TaskCompletionSource<GuardrailVerdict>(TaskCreationOptions.RunContinuationsAsynchronously);
        ValueTask<GuardrailVerdict> Deaf(string text, CancellationToken ct)
        {
            asked.TrySetResult();
            return new ValueTask<GuardrailVerdict>(answer.Task);
        }

        var running = Runner.RunAsync(GuardrailStage.Input, [("deaf", Deaf)], "text", static (c, _) => c, cancel.Token).AsTask();
        await asked.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        await cancel.CancelAsync();
        answer.TrySetResult(GuardrailVerdict.Allowed);

        await FluentActions.Awaiting(() => running.WaitAsync(TimeSpan.FromSeconds(30), Ct)).Should().ThrowAsync<OperationCanceledException>();
    }

    [Fact]
    public async Task A_block_of_a_guardrail_that_answered_is_not_a_failure_and_a_change_is_noted_as_answered()
    {
        var outcome = await RunAsync(
            ("mask", (_, _) => ValueTask.FromResult<GuardrailVerdict>(new GuardrailVerdict.Change(JsonSerializer.SerializeToElement("masked"), "a card number"))),
            ("policy", (text, _) => ValueTask.FromResult<GuardrailVerdict>(new GuardrailVerdict.Block("not about " + text))));

        outcome.Notes.Select(n => (n.Guardrail, n.Verdict, n.Reason, n.Failed)).Should().Equal(("mask", "change", "a card number", false), ("policy", "block", "not about masked", false));
        outcome.Stop!.Code.Should().Be(AgentErrorCodes.GuardrailBlocked);
    }

    [Fact]
    public async Task A_stage_without_its_guardrails_or_how_to_apply_a_change_is_refused()
    {
        await FluentActions.Awaiting(() => Runner.RunAsync<string>(GuardrailStage.Input, null!, "text", static (c, _) => c, Ct).AsTask())
            .Should().ThrowAsync<ArgumentNullException>().WithParameterName("guardrails");
        await FluentActions.Awaiting(() => Runner.RunAsync(GuardrailStage.Input, [], "text", null!, Ct).AsTask())
            .Should().ThrowAsync<ArgumentNullException>().WithParameterName("apply");
    }

    [Fact]
    public void Approval_on_expiry_in_an_escalation_rule_and_empty_entries_of_the_settings_are_found()
    {
        var definition = new AgentDefinition
        {
            Name = "support",
            Instructions = "x",
            Model = new Prism.Gateway.ModelTarget.Default(Prism.Gateway.ModelKind.Chat),
            Guardrails = new GuardrailSet { Escalations = new Dictionary<string, ApprovalRule> { ["cap"] = new() { Approvers = ["a"], OnExpiry = ApprovalExpiryAction.Approve } } },
        };

        ApprovalsOptionsValidator.CheckAgent(definition, new ApprovalsOptions()).Should().ContainSingle().Which.Setting.Should().Be("Guardrails.Escalations[cap].OnExpiry");
        ApprovalsOptionsValidator.CheckAgent(definition, new ApprovalsOptions { AllowApproveOnExpiry = true }).Should().BeEmpty();
        ApprovalsOptionsValidator.Collect(new ApprovalsOptions { Rules = null! }, "p").Should().ContainSingle().Which.Setting.Should().Be("p:Rules");
        ApprovalsOptionsValidator.Collect(new ApprovalsOptions { Rules = [null!] }, "p").Should().ContainSingle().Which.Setting.Should().Be("p:Rules:0");
    }
}
