using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using static Prism.Agents.Tests.Runtime.Steppers;
using static Prism.Agents.Tests.ToolCalls.ExecutionRigs;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.3: a failure is retried at one level only (design 06, section 4.2; ADR-014, STA-15). A call that the pipeline retried and
/// settled is a result of the step: neither the step nor the run host repeats it, and the model is not asked again because of it.</summary>
[Trait("Category", "Component")]
public sealed class RetryLevelTests
{
    private static readonly ToolRetryPolicy Three = new(3, TimeSpan.Zero, TimeSpan.Zero);

    [Fact]
    public async Task A_call_the_pipeline_retried_is_not_retried_again_by_the_step_or_the_host()
    {
        await using var rig = await ToolRigAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("The service is down.")],
            find: o => o.Retry = Three, runHost: true);
        rig.Find.Fails(new ToolTransientException("The order service is busy."));

        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        var result = await handle.WaitAsync(Ct);

        result.Status.Should().Be(RunStatus.Completed, "the failure is a result that the model read");
        rig.Find.Calls.Should().HaveCount(3, "the pipeline's attempts, and no more");
        rig.ModelCalls.Should().Be(2, "the step was not repeated");
        var call = (await rig.StepAsync(RunCursor.Start(handle.Tenant, handle.Id), 0))!.Calls.Single();
        (call.State, call.ErrorCode).Should().Be((ToolCallState.Failed, AgentErrorCodes.ToolFailed));
    }

    [Fact]
    public async Task A_permanent_failure_is_attempted_once_at_every_level()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("It failed.")], runHost: true);
        rig.Refund.Fails(new InvalidOperationException("the payment service refused"));

        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        await handle.WaitAsync(Ct);

        rig.Refund.Calls.Should().ContainSingle();
        rig.ModelCalls.Should().Be(2);
    }
}
