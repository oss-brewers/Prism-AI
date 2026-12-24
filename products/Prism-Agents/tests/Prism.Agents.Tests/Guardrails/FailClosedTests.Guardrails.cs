using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Guardrails;
using Prism.Agents.Tests.Hosting;
using Prism.Agents.Tests.Runtime;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.8: a guardrail fails closed at each stage (design 06, section 9; SEC-9). One that throws blocks, and one that does not answer within
/// its time blocks, with <c>guardrail.unavailable</c>: no failure of a guardrail lets content through, and nothing of the failure reaches the
/// model or the caller.</summary>
public sealed partial class FailClosedTests
{
    public static TheoryData<string, bool> GuardrailFailures => new()
    {
        { "input", true }, { "input", false }, { "tool call", true }, { "tool call", false }, { "output", true }, { "output", false },
    };

    [Theory]
    [MemberData(nameof(GuardrailFailures))]
    public async Task A_guardrail_that_throws_or_does_not_answer_in_time_blocks(string stage, bool throws)
    {
        var input = new InputGuardrail("in") { Throws = throws, Hangs = !throws };
        var toolCall = new ToolCallGuardrail("call") { Throws = throws, Hangs = !throws };
        var output = new OutputGuardrail("out") { Throws = throws, Hangs = !throws };
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded.")], a =>
        {
            _ = stage switch
            {
                "input" => a.AddGuardrail(input),
                "tool call" => a.AddGuardrail(toolCall),
                _ => a.AddGuardrail(output),
            };
        }, runHost: true);
        TaskCompletionSource asked = stage switch { "input" => input.Asked, "tool call" => toolCall.Asked, _ => output.Asked };

        var run = rig.Host.Runner.RunAsync(Hosts.Request(), Ct).AsTask();
        if (!throws)
        {
            await asked.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            // Past the guardrail's own ten seconds, and short of the screening stage's limit, which allows a second more.
            rig.Host.Time.Advance(TimeSpan.FromSeconds(10.5));
        }

        if (stage == "input")
        {
            var refused = (await ((Func<Task>)(() => run)).Should().ThrowAsync<RunRefusedException>()).Which;
            refused.Error.Code.Should().Be(AgentErrorCodes.GuardrailUnavailable);
            refused.Message.Should().NotContain("secret-model");
            rig.ModelCalls.Should().Be(0);
            return;
        }

        var result = await run.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        if (stage == "tool call")
        {
            result.Status.Should().Be(RunStatus.Completed, "a denial is a result, and the run goes on");
            rig.Refund.Calls.Should().BeEmpty();
            var call = (await rig.StepAsync(RunCursor.Start(rig.Host.Tenant, result.Run), 0))!.Calls.Single();
            (call.Verdict, call.VerdictReason).Should().Be((Prism.Agents.Storage.ToolVerdict.Deny, "guardrail.unavailable: The call of 'refund_order' could not be checked by a guardrail, so it did not run."));
            return;
        }

        (result.Status, result.EndReason, result.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.GuardrailBlocked, AgentErrorCodes.GuardrailUnavailable));
        result.Output.Should().BeNull("no failure of a guardrail lets content through");
        result.Error.Message.Should().NotContain("secret-model");
    }
}
