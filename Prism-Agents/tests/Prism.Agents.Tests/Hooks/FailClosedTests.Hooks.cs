using Prism.Agents.Hooks;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Hooks;
using Prism.Agents.Tests.Runtime;
using static Prism.Agents.Tests.Runtime.Steppers;
using StoredVerdict = Prism.Agents.Storage.ToolVerdict;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-1.10: a hook fails closed (design 04, section 8; SEC-9). A hook that throws, or does not answer within the agent's hook time
/// limit, stops its operation: a run or a model call ends the run with <c>hook.vetoed</c>, a tool call is denied, and none of these is reported
/// as an approval or lets the operation through.</summary>
public sealed partial class FailClosedTests
{
    public static TheoryData<string> HookOperations => ["before-run", "before-model", "after-model", "before-tool", "after-tool"];

    [Theory]
    [MemberData(nameof(HookOperations))]
    public async Task A_hook_that_throws_stops_the_operation(string operation)
    {
        var hook = new ScriptedHook("h") { ThrowsAt = operation };
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")], a => a.AddHooks(hook));

        await AssertStoppedAsync(rig, operation, async run => await rig.RunAsync(RunCursor.Start(rig.Host.Tenant, run)));
    }

    [Theory]
    [MemberData(nameof(HookOperations))]
    public async Task A_hook_that_does_not_answer_in_time_stops_the_operation(string operation)
    {
        var hook = new ScriptedHook("h") { HangsAt = operation };
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.AddHooks(hook).WithHookTimeout(TimeSpan.FromSeconds(5)));

        await AssertStoppedAsync(rig, operation, async run =>
        {
            var advance = rig.RunAsync(RunCursor.Start(rig.Host.Tenant, run));
            await hook.Asked.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
            rig.Host.Time.Advance(TimeSpan.FromSeconds(6));
            await advance.WaitAsync(TimeSpan.FromSeconds(30), Ct);
        }, hook);
    }

    // The run is started (a before-run failure refuses the start), then driven; the operation that failed did not proceed, and nothing reports
    // it as allowed.
    private static async Task AssertStoppedAsync(Rig rig, string operation, Func<RunId, Task> drive, ScriptedHook? hanging = null)
    {
        var run = RunId.New(rig.Host.Time);
        var start = rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()], Run = run }, Ct).AsTask();
        if (operation == "before-run")
        {
            if (hanging is not null)
            {
                await hanging.Asked.Task.WaitAsync(TimeSpan.FromSeconds(30), Ct);
                rig.Host.Time.Advance(TimeSpan.FromSeconds(6));
            }

            var refused = () => start;
            (await refused.Should().ThrowAsync<RunRefusedException>()).Which.Error.Code.Should().Be(AgentErrorCodes.HookVetoed);
            (await rig.Runs.GetAsync(rig.Host.Tenant, run, Ct))!.EndReason.Should().Be(RunEndReason.HookVetoed);
            rig.ModelCalls.Should().Be(0);
            return;
        }

        await start;
        await drive(run);
        var record = (await rig.Runs.GetAsync(rig.Host.Tenant, run, Ct))!;
        var step = (await rig.Journal.ReadAsync(rig.Host.Tenant, run, 0, Ct)).Step;
        switch (operation)
        {
            case "before-model" or "after-model":
                (record.Status, record.EndReason, record.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.HookVetoed, AgentErrorCodes.HookVetoed));
                record.Error.Message.Should().NotContain("secret-hook-store", "the failure's detail is logged, not reported");
                rig.Model.Calls.Should().Be(operation == "before-model" ? 0 : 1);
                step.Should().BeNull("no response of a failed hook is recorded");
                rig.Refund.Calls.Should().BeEmpty();
                break;
            case "before-tool":
                rig.Refund.Calls.Should().BeEmpty();
                var denied = step!.Calls.Single();
                (denied.Verdict, denied.State).Should().Be((StoredVerdict.Deny, ToolCallState.Denied), "a failed hook is never an approval");
                denied.VerdictReason.Should().StartWith("hook.vetoed: ").And.NotContain("secret-hook-store");
                break;
            default:
                var failed = step!.Calls.Single();
                (failed.State, failed.ErrorCode).Should().Be((ToolCallState.Failed, AgentErrorCodes.HookVetoed), "the result is withheld and the call recorded as failed");
                failed.Result!.Value.GetString().Should().StartWith("hook.vetoed: ").And.NotContain("refunded");
                break;
        }
    }
}
