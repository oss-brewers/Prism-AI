using System.Diagnostics;
using Prism.Agents.Diagnostics;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Gateway;
using Prism.Gateway.Testing;
using static Prism.Agents.Diagnostics.PrismAgentsTelemetryNames;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Runtime.RunEndReasonTests;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Diagnostics;

/// <summary>WP-8.1: the spans of a run (design 11, section 2; OBS-1, SUITE-OBS-1): the tree of a run with a tool call, the gateway's model span
/// beneath the step, a segment that resumes in another process joining the run's trace as <c>Prism:Agents:Telemetry:ResumeMode</c> says, and an
/// error marking the span it belongs to.</summary>
[Trait("Category", "Component")]
public sealed class TraceShapeTests
{
    [Fact]
    public async Task The_span_tree_of_a_run_with_a_tool_call_matches_the_snapshot()
    {
        using var spans = new SpanCapture();
        await using var rig = await RigAsync([Find("42"), ScriptedSteps.Answer("It shipped on Monday.")], runHost: true);

        var result = await rig.Host.Runner.RunAsync(Request(), Ct);

        result.Status.Should().Be(RunStatus.Completed);
        var tree = SpanCapture.Tree(await SpansAsync(spans, result.Run, s => s.Count(a => a.OperationName == Spans.Run) == 1 && s.Any(a => a.OperationName == Spans.StepCommit && Step(a) == 1)));
        var expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Snapshots", "trace-shape-tool.txt")).ReplaceLineEndings("\n");
        if (!string.Equals(tree, expected, StringComparison.Ordinal))
        {
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "Snapshots", "trace-shape-tool.received.txt"), tree);
        }

        tree.Should().Be(expected, "the spans of a run are the shape of design 11, figure 1");
    }

    [Fact]
    public async Task The_gateways_model_span_is_a_descendant_of_the_step()
    {
        using var spans = new SpanCapture();
        await using var rig = await RigAsync([ScriptedSteps.Answer("It shipped on Monday.")], runHost: true);

        var result = await rig.Host.Runner.RunAsync(Request(), Ct);

        var all = await SpansAsync(spans, result.Run, s => s.Any(a => a.Source.Name == "Prism.Gateway"));
        var model = all.First(a => a.Source.Name == "Prism.Gateway");
        var step = Ancestors(all, model).FirstOrDefault(a => a.OperationName == Spans.Step);
        step.Should().NotBeNull("the gateway's span is beneath the step that called it");
        (step!.GetTagItem(Attributes.RunId), step.GetTagItem(Attributes.TenantId), step.GetTagItem(Attributes.Step)).Should().Be((result.Run.Value, rig.Host.Tenant.Value, 0));
        Ancestors(all, step).Select(a => a.OperationName).Should().Equal(Spans.Run);
        all.Should().Contain(a => a.DisplayName.StartsWith("invoke_agent support", StringComparison.Ordinal) && Ancestors(all, a).Contains(step), "the framework's agent span is beneath the step");
    }

    [Theory]
    [InlineData(TelemetryResumeMode.Continue)]
    [InlineData(TelemetryResumeMode.Link)]
    public async Task A_resume_in_another_process_joins_the_trace_as_configured(TelemetryResumeMode mode)
    {
        using var spans = new SpanCapture();
        await using var rig = await RigAsync([Find("42"), ScriptedSteps.Answer("It shipped on Monday.")], host: h => h.WithOptions(o => o.Telemetry.ResumeMode = mode));
        var caller = new Activity("caller").SetIdFormat(ActivityIdFormat.W3C).Start();
        RunCursor cursor;
        try
        {
            cursor = await rig.StartAsync();
        }
        finally
        {
            caller.Stop();
        }

        // The first process advances step 0 and is lost; another advances step 1 with a stepper and a segment of its own.
        (await rig.Stepper().AdvanceAsync(cursor, new TestSegment("instance-1"), Ct)).Should().BeOfType<StepOutcome.Continue>();
        (await rig.Stepper().AdvanceAsync(cursor.Next(), new TestSegment("instance-2"), Ct)).Should().BeOfType<StepOutcome.Finished>();

        var resumed = spans.OfRun(cursor.Run).Single(a => a.OperationName == Spans.Run && Equals(a.GetTagItem(Attributes.HostInstance), "instance-2"));
        resumed.GetTagItem(Attributes.Resumed).Should().Be(true);
        resumed.Links.Select(l => l.Context.TraceId).Should().Equal([caller.TraceId], "a resumed segment links to the run's trace");
        if (mode == TelemetryResumeMode.Continue)
        {
            (resumed.TraceId, resumed.ParentSpanId).Should().Be((caller.TraceId, caller.SpanId), "the resumed segment continues the caller's trace");
        }
        else
        {
            resumed.TraceId.Should().NotBe(caller.TraceId, "Link starts a new trace");
            resumed.ParentSpanId.Should().Be(default(ActivitySpanId));
        }

        spans.OfTrace(caller.TraceId).Should().Contain(a => a.OperationName == Spans.Step && Step(a) == 0, "the first segment is a child of the caller's span");
    }

    [Fact]
    public async Task A_failed_model_call_marks_the_step_and_the_run()
    {
        using var spans = new SpanCapture();
        await using var rig = await RigAsync([ScriptedResponse.Failing(new ModelRequestException("400", null, null))], runHost: true);

        var result = await rig.Host.Runner.RunAsync(Request(), Ct);

        result.Error!.Code.Should().Be(AgentErrorCodes.ModelBadRequest);
        var all = await SpansAsync(spans, result.Run, s => s.Any(a => a.OperationName == Spans.Run));
        var step = all.Single(a => a.OperationName == Spans.Step);
        var run = all.Single(a => a.OperationName == Spans.Run);
        (step.Status, step.GetTagItem(Attributes.ErrorCode)).Should().Be((ActivityStatusCode.Error, AgentErrorCodes.ModelBadRequest));
        (run.Status, run.GetTagItem(Attributes.ErrorCode), run.GetTagItem(Attributes.EndReason)).Should().Be((ActivityStatusCode.Error, AgentErrorCodes.ModelBadRequest, "model_failed"));
    }

    [Fact]
    public async Task A_failed_tool_marks_its_own_span_and_not_the_step()
    {
        using var spans = new SpanCapture();
        await using var rig = await RigAsync([Find("42"), ScriptedSteps.Answer("The lookup failed.")], runHost: true);
        rig.Find.Fails(new InvalidOperationException("the order system is down"));

        var result = await rig.Host.Runner.RunAsync(Request(), Ct);

        result.Status.Should().Be(RunStatus.Completed);
        var all = await SpansAsync(spans, result.Run, s => s.Count(a => a.OperationName == Spans.Step) == 2 && s.Any(a => a.OperationName == Spans.Run));
        var tool = all.Single(a => a.OperationName.StartsWith(Spans.ExecuteTool, StringComparison.Ordinal));
        (tool.Status, tool.GetTagItem(Attributes.ToolOutcome), tool.GetTagItem(Attributes.ToolRisk), tool.GetTagItem(Attributes.ToolVerdict)).Should().Be(
            (ActivityStatusCode.Error, (object)"failed", (object)"readonly", (object)"allow"));
        tool.GetTagItem(Attributes.ErrorCode).Should().NotBeNull();
        all.Where(a => a.OperationName is Spans.Step or Spans.Run).Should().OnlyContain(a => a.Status != ActivityStatusCode.Error);
    }

    [Fact]
    public async Task A_replayed_step_has_a_step_span_and_no_model_span()
    {
        using var spans = new SpanCapture();
        await using var rig = await RigAsync([Find("42"), ScriptedSteps.Answer("It shipped on Monday.")]);
        var cursor = await rig.StartAsync();
        var journal = new RecordingJournal(rig.Journal) { CrashAfter = "T1" };
        var crash = async () => await rig.Stepper(journal).AdvanceAsync(cursor, new TestSegment(), Ct);
        await crash.Should().ThrowAsync<SimulatedCrashException>();

        await rig.RunAsync(cursor, new TestSegment("instance-2"));

        var all = spans.OfRun(cursor.Run);
        var replayed = all.Where(a => a.OperationName == Spans.Step && Step(a) == 0 && Equals(a.GetTagItem(Attributes.Replayed), true)).ToList();
        replayed.Should().ContainSingle("the step entered again was replayed from its journal");
        all.Where(a => a.Source.Name == "Prism.Gateway").Should().NotContain(a => Ancestors(all, a).Contains(replayed[0]), "a replayed step reaches no model");
        all.Single(a => a.OperationName == Spans.Step && Step(a) == 0 && a.Status == ActivityStatusCode.Error).GetTagItem(Attributes.ErrorCode).Should().Be(AgentErrorCodes.Unexpected);
    }

    [Fact]
    public async Task A_listener_that_throws_as_the_steppers_spans_end_fails_neither_the_step_nor_the_run()
    {
        await using var rig = await RigAsync([Find("42"), ScriptedSteps.Answer("It shipped on Monday.")]);
        var cursor = await rig.StartAsync();
        var thrown = 0;

        // The listener throws only for the spans of this run, so that tests running side by side see none of it.
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => s.Name == PrismAgentsTelemetry.Name,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = a =>
            {
                if (a.OperationName is Spans.Step or Spans.Run && Equals(a.GetTagItem(Attributes.RunId), cursor.Run.Value))
                {
                    Interlocked.Increment(ref thrown);
                    throw new InvalidOperationException("The listener is broken.");
                }
            },
        };
        ActivitySource.AddActivityListener(listener);

        (await rig.Stepper().AdvanceAsync(cursor, new TestSegment(), Ct)).Should().BeOfType<StepOutcome.Continue>();
        var last = await rig.Stepper().AdvanceAsync(cursor.Next(), new TestSegment(), Ct);

        last.Should().BeOfType<StepOutcome.Finished>().Which.Completion.Status.Should().Be(RunStatus.Completed);
        Volatile.Read(ref thrown).Should().BeGreaterThanOrEqualTo(3, "the listener threw as each step's span and the run's span ended");
    }

    internal static int? Step(Activity activity) => activity.GetTagItem(Attributes.Step) as int?;

    internal static IEnumerable<Activity> Ancestors(IReadOnlyList<Activity> all, Activity span)
    {
        for (var parent = all.FirstOrDefault(a => a.SpanId == span.ParentSpanId); parent is not null; parent = all.FirstOrDefault(a => a.SpanId == parent.ParentSpanId))
        {
            yield return parent;
        }
    }

    // The spans of a run once they are all stopped: the run's last span stops just after its result is returned.
    internal static async Task<IReadOnlyList<Activity>> SpansAsync(SpanCapture spans, RunId run, Func<IReadOnlyList<Activity>, bool> complete)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        patience.CancelAfter(TimeSpan.FromSeconds(20));
        while (true)
        {
            var all = spans.OfRun(run);
            if (complete(all))
            {
                return all;
            }

            await Task.Delay(5, patience.Token);
        }
    }
}
