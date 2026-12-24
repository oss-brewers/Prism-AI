using Microsoft.Extensions.AI;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Gateway;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.11: cancellation (design 04, section 9.4; AGT-6). A run is cancelled between steps, during a model call, during a tool call and
/// while it waits for a decision; what was recorded stays, a call that had started keeps its start, and the run ends cancelled. Cancelling twice
/// is harmless. Each on the streaming and the non-streaming path, the latter with a model that cannot stream.</summary>
[Trait("Category", "Component")]
public sealed class CancellationTests
{
    public static TheoryData<bool> Paths => [false, true];

    [Fact]
    public async Task Cancelling_between_steps_takes_no_further_step()
    {
        await using var rig = await RigAsync([RunEndReasonTests.Find("42"), ScriptedSteps.Answer("unused")]);
        var cursor = await rig.StartAsync();
        var next = (await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct)).Should().BeOfType<StepOutcome.Continue>().Which.Next;
        using var cancelled = new CancellationTokenSource();
        await cancelled.CancelAsync();

        var advance = () => rig.Stepper().AdvanceAsync(next, new TestSegment(), cancelled.Token).AsTask();

        await advance.Should().ThrowAsync<OperationCanceledException>();
        rig.ModelCalls.Should().Be(1, "the next step asked the model nothing");
        (await rig.StepAsync(cursor, 1)).Should().BeNull("and wrote nothing");
        (await rig.RecordAsync(cursor)).StepCount.Should().Be(1, "what was recorded stays");
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task Cancelling_during_a_model_call_ends_the_run_cancelled(bool streaming)
    {
        await using var rig = await HostRigAsync(streaming, [new ScriptedResponse { Text = "late", Delay = TimeSpan.FromHours(1) }]);
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        await RunEndReasonTests.WaitUntilAsync(() => Model(rig, streaming).Calls == 1);

        await handle.CancelAsync("the user left", Ct);
        var result = await handle.WaitAsync(Ct);

        AssertCancelled(result);
        (await rig.Journal.ReadAsync(handle.Tenant, handle.Id, 0, Ct)).Step.Should().BeNull("the response never came, and nothing of the step is recorded");
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task Cancelling_during_a_tool_call_ends_the_run_cancelled_and_the_call_keeps_its_start(bool streaming)
    {
        await using var rig = await HostRigAsync(streaming, [ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("unused")]);
        rig.Refund.Blocks();
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        await RunEndReasonTests.WaitUntilAsync(() => rig.Refund.Calls.Count == 1);

        await handle.CancelAsync(null, Ct);
        var result = await handle.WaitAsync(Ct);

        AssertCancelled(result);
        var step = (await rig.Journal.ReadAsync(handle.Tenant, handle.Id, 0, Ct)).Step!;
        var call = step.Calls.Single();
        (call.State, call.Attempts, call.StartedAt is not null, call.Result is null).Should().Be((ToolCallState.Started, 1, true, true),
            "what is known of the call is its start; no result is made up for it");
        step.CommittedAt.Should().BeNull("the step in flight is not committed");
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task Cancelling_while_waiting_for_a_decision_ends_the_run_cancelled(bool streaming)
    {
        await using var rig = await HostRigAsync(streaming, [ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("unused")],
            a => a.RequireApproval(r => r.ForRisk(Prism.Agents.Tools.ToolRisk.StateChanging).AssignTo("user:ana")));
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        await WaitForStatusAsync(rig, handle, RunStatus.WaitingForApproval);

        await handle.CancelAsync("no longer needed", Ct);
        var result = await handle.WaitAsync(Ct);

        AssertCancelled(result);
        result.Error!.Message.Should().Contain("no longer needed");
        rig.Refund.Calls.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task Cancelling_twice_is_harmless(bool streaming)
    {
        await using var rig = await HostRigAsync(streaming, [RunEndReasonTests.Find("42"), ScriptedSteps.Answer("unused")]);
        rig.Find.Blocks();
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        await RunEndReasonTests.WaitUntilAsync(() => rig.Find.Calls.Count == 1);

        await handle.CancelAsync("first", Ct);
        try
        {
            // A second cancellation is a no-op while the first is in hand, or says that the run has ended.
            await handle.CancelAsync("second", Ct);
        }
        catch (AgentException e) when (e.Error.Code == AgentErrorCodes.RunAlreadyEnded)
        {
        }

        var result = await handle.WaitAsync(Ct);
        var late = () => handle.CancelAsync("late", Ct).AsTask();

        AssertCancelled(result);
        result.Error!.Message.Should().Contain("first", "the first cancellation stands");
        (await late.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.RunAlreadyEnded, "a run that has ended says so, and changes nothing");
        (await handle.WaitAsync(Ct)).EndReason.Should().Be(RunEndReason.Cancelled);
    }

    private static void AssertCancelled(RunResult result) =>
        (result.Status, result.EndReason, result.Error!.Code).Should().Be((RunStatus.Cancelled, RunEndReason.Cancelled, AgentErrorCodes.RunCancelled));

    // A host that runs its runs, with the agent on a model that streams, or on one that cannot (so that the step takes the whole path).
    private static Task<Rig> HostRigAsync(bool streaming, ScriptedResponse[] script, Action<Prism.Agents.Definition.AgentBuilder>? agent = null) =>
        RigAsync(streaming ? script : [], a =>
        {
            if (!streaming)
            {
                a.UseModel("scripted/whole");
            }

            agent?.Invoke(a);
        }, h => h.WithModels(p => p.AddChatModel("whole", capabilities: ModelCapabilities.Tools).Enqueue(streaming ? [] : script)), runHost: true);

    private static ScriptedChatClient Model(Rig rig, bool streaming) => streaming ? rig.Model : rig.Host.Model("whole");

    private static async Task WaitForStatusAsync(Rig rig, RunHandle handle, RunStatus status)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(20));
        while ((await rig.Runs.GetAsync(handle.Tenant, handle.Id, Ct))?.Status != status)
        {
            await Task.Delay(5, patience.Token);
        }
    }
}
