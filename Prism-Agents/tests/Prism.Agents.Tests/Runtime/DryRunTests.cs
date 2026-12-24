using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.ToolCalls;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.11: a dry run (design 04, section 9.5; design 06, section 11; AGT-17). No tool with side effects runs: the model reads "not
/// executed: dry run" with the call that would have been made, and the call is recorded with that outcome. Read-only tools run. The model is told
/// in its instructions, and the run, its result and every one of its events are marked. On both paths.</summary>
[Trait("Category", "Component")]
public sealed class DryRunTests
{
    public static TheoryData<bool> Paths => [false, true];

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task No_tool_with_side_effects_runs(bool streaming)
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("refund_order", new { number = "42" }, "c1"), ("close_account", new { id = "7" }, "c2")), ScriptedSteps.Answer("I would refund it.")]);
        var cursor = await StartDryAsync(rig);

        await rig.RunAsync(cursor, streaming: streaming);

        rig.Refund.Calls.Should().BeEmpty();
        rig.Close.Calls.Should().BeEmpty();
        var refund = await rig.ResultTextAsync(cursor, "c1");
        refund.Should().Contain("not executed: dry run").And.Contain("refund_order").And.Contain("42");
        var calls = (await rig.StepAsync(cursor, 0))!.Calls;
        calls.Should().OnlyContain(c => c.State == ToolCallState.Completed && c.Result!.Value.GetProperty("status").GetString() == "not executed: dry run",
            "a call that is not executed is recorded with that outcome");
        rig.Model.Requests[0].Options!.Instructions.Should().Contain("This run is a dry run");
        var audit = await rig.Host.Services.GetRequiredService<IAuditStore>().ReadAsync(rig.Host.Tenant, new AuditRange { Run = cursor.Run }, Ct).ToListAsync(Ct);
        var refused = audit.Single(r => r.TargetId == "refund_order");
        (refused.ActorKind, refused.ActorId, refused.Action, refused.TargetKind, refused.Outcome).Should().Be(("agent", "support", "tool.call", "tool", "not_executed"));
        refused.Details.Should().Contain(new Dictionary<string, string> { ["step"] = "0", ["call_id"] = "c1", ["risk"] = "StateChanging", ["dry_run"] = "true" });
        refused.Details["arguments_sha256"].Should().Be(calls.Single(c => c.CallId == "c1").ArgumentsSha256);
        calls.Single(c => c.CallId == "c1").Result!.Value.GetProperty("arguments").GetProperty("number").GetString().Should().Be("42");
    }

    [Theory]
    [MemberData(nameof(Paths))]
    public async Task Read_only_tools_run(bool streaming)
    {
        await using var rig = await RigAsync([RunEndReasonTests.Find("42"), ScriptedSteps.Answer("It left on Monday.")]);
        var cursor = await StartDryAsync(rig);

        await rig.RunAsync(cursor, streaming: streaming);

        rig.Find.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task The_run_and_its_events_are_marked_as_a_dry_run()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("I would refund it.")], runHost: true);

        var result = await rig.Host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [Ask()], DryRun = true }, Ct);

        result.DryRun.Should().BeTrue();
        (await rig.Runs.GetAsync(rig.Host.Tenant, result.Run, Ct))!.DryRun.Should().BeTrue();
        var events = await result.Events.ToListAsync(Ct);
        events.Should().NotBeEmpty().And.OnlyContain(e => e.DryRun, "no event of a dry run can be mistaken for one of a real run");
        events.OfType<ToolCompletedEvent>().Single().Outcome.Should().Be(ToolCallOutcome.NotExecuted);
    }

    [Fact]
    public async Task The_events_of_a_real_run_are_not_marked()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("It left on Monday.")], runHost: true);

        var result = await rig.Host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);

        result.DryRun.Should().BeFalse();
        (await result.Events.ToListAsync(Ct)).Should().OnlyContain(e => !e.DryRun);
    }

    private static async Task<RunCursor> StartDryAsync(Rig rig)
    {
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()], DryRun = true }, Ct);
        return RunCursor.Start(handle.Tenant, handle.Id);
    }
}
