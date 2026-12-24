using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Hosting;
using Prism.Agents.Tests.Runtime;
using Prism.Gateway;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Events;

/// <summary>WP-1.9: the events of a run (design 04, section 7.1; AGT-5). The stored events of a text run, a tool run and a failed run match
/// their snapshots (<c>Snapshots/run-events-*.txt</c>); their sequences have no gap; a step entered again emits no duplicate of a stored event.</summary>
[Trait("Category", "Component")]
public sealed class RunEventSequenceTests
{
    [Fact]
    public async Task The_events_of_a_text_run_match_the_snapshot()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("Order 42 left on Monday.").WithUsage(30, 7)], runHost: true);

        var events = await StoredAsync(rig);

        Snapshot("run-events-text.txt", events);
    }

    [Fact]
    public async Task The_events_of_a_tool_run_match_the_snapshot()
    {
        await using var rig = await RigAsync([
            ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("unknown_tool", null, "c2")),
            ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c3"),
            ScriptedSteps.Answer("Refunded."),
        ], a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads")), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);
        var parked = await rig.StatusAsync(handle, Runs.RunStatus.WaitingForApproval);
        await handle.DecideAsync(parked.Pending[0].RequestId, ApprovalOutcome.Approve("user:ana"), Ct);
        await handle.WaitAsync(Ct);

        var events = (await rig.RunHost().ReadEventsAsync(handle.Tenant, handle.Id, 0, follow: false, Ct).CollectAsync()).Select(e => e.Event).ToList();

        Snapshot("run-events-tool.txt", events);
        events.OfType<ToolCompletedEvent>().Select(e => (e.CallId, e.Outcome)).Should().BeEquivalentTo([("c1", ToolCallOutcome.Succeeded), ("c2", ToolCallOutcome.Denied), ("c3", ToolCallOutcome.Succeeded)]);
        events.OfType<StepStartedEvent>().Select(e => e.Step).Should().Equal([0, 1, 2], "the step that waited and resumed starts once");
        events.OfType<ModelCompletedEvent>().Select(e => e.Step).Should().Equal([0, 1, 2], "the replayed response emits no second model.completed");
    }

    [Fact]
    public async Task The_events_of_a_failed_run_match_the_snapshot()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("find_order", new { number = "1" }, "c1"), ScriptedResponse.Failing(new ModelRequestException("400", null, null))], runHost: true);

        var events = await StoredAsync(rig);

        Snapshot("run-events-failed.txt", events);
        var ended = events[^1].Should().BeOfType<RunEndedEvent>().Which;
        (ended.Type, ended.Reason, ended.Error!.Code, ended.Usage.ModelCalls).Should().Be(("run.failed", Runs.RunEndReason.ModelFailed, AgentErrorCodes.ModelBadRequest, 1));
    }

    [Fact]
    public async Task Stored_events_have_gap_free_sequences_and_stable_identifiers()
    {
        await using var rig = await RigAsync([Find("1"), Find("2"), ScriptedSteps.Answer("Done.")], runHost: true);

        var events = await StoredAsync(rig);

        events.Select(e => e.Sequence).Should().Equal(Enumerable.Range(1, events.Count).Select(i => (long)i));
        events.Should().OnlyContain(e => e.Id == $"{e.Run}:{e.Sequence}" && e.SchemaVersion == 1);
    }

    [Fact]
    public async Task A_step_entered_again_after_a_crash_emits_no_duplicate_of_a_stored_event()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("find_order", new { number = "1" }, "c1"), ("refund_order", new { number = "1" }, "c2")), ScriptedSteps.Answer("Done.")]);
        var cursor = await rig.StartAsync();
        var segment = new TestSegment();
        var crashing = new RecordingJournal(rig.Journal) { CrashBefore = "T5" };
        var crash = async () => await rig.Stepper(crashing).AdvanceAsync(cursor, segment, Ct);
        await crash.Should().ThrowAsync<SimulatedCrashException>();

        await rig.RunAsync(cursor, segment);

        var stored = segment.Events.Where(e => !e.IsTransient).ToList();
        stored.GroupBy(e => (e.Type, e.Step, (e as ToolStartedEvent)?.CallId ?? (e as ToolCompletedEvent)?.CallId)).Should().OnlyContain(g => g.Count() == 1,
            "the replayed step reuses the response and the results, and emits none of their events again");
        stored.Select(e => e.Type).Should().Equal("step.started", "model.completed", "tool.started", "tool.completed", "tool.started", "tool.completed",
            "step.completed", "step.started", "model.completed", "step.completed", "run.completed");
    }

    internal static async Task<List<RunEvent>> StoredAsync(Runtime.Rig rig, string text = "Where is my order 42?")
    {
        var handle = await rig.Host.Runner.StartAsync(Request(text), Ct);
        await handle.WaitAsync(Ct);
        return (await rig.RunHost().ReadEventsAsync(handle.Tenant, handle.Id, 0, follow: false, Ct).CollectAsync()).Select(e => e.Event).ToList();
    }

    // A snapshot holds each stored event's type, step and the facts that do not vary from run to run; a run of the test writes what it saw
    // beside it as *.received.txt when it differs.
    internal static void Snapshot(string name, IReadOnlyList<RunEvent> events)
    {
        var lines = events.Where(e => !e.IsTransient).Select(Line).ToList();
        var path = Path.Combine(AppContext.BaseDirectory, "Snapshots", name);
        var expected = File.Exists(path) ? File.ReadAllLines(path).Where(l => l.Length > 0 && !l.StartsWith('#')).ToList() : [];
        if (!expected.SequenceEqual(lines))
        {
            File.WriteAllLines(Path.ChangeExtension(path, ".received.txt"), lines);
        }

        lines.Should().Equal(expected, $"the events match Snapshots/{name}");
    }

    private static string Line(RunEvent e)
    {
        var detail = e switch
        {
            RunStartedEvent s => $"session={(s.Session.Value.Length > 0 ? "set" : "none")}",
            ModelCompletedEvent m => $"model={m.Model} input={m.Usage.InputTokens} output={m.Usage.OutputTokens} finish={m.FinishReason}",
            ToolStartedEvent t => $"call={t.CallId} tool={t.Tool} risk={t.Risk} attempt={t.Attempt}",
            ToolCompletedEvent t => $"call={t.CallId} tool={t.Tool} outcome={t.Outcome} error={t.ErrorCode}",
            StepCompletedEvent s => $"input={s.Usage.InputTokens} output={s.Usage.OutputTokens}",
            ApprovalRequestedEvent a => $"call={a.CallId} tool={a.Tool}",
            ApprovalDecidedEvent a => $"decision={a.Decision} by={a.DecidedBy}",
            RunEndedEvent r => $"status={r.Status} reason={r.Reason} error={r.Error?.Code} calls={r.Usage.ModelCalls} input={r.Usage.InputTokens} output={r.Usage.OutputTokens}",
            _ => string.Empty,
        };
        return $"{e.Sequence} {e.Type} step={e.Step?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "-"} agent={e.Agent} {detail}".TrimEnd();
    }
}
