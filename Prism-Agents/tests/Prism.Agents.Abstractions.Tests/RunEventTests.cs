using System.Text.Json;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Abstractions.Tests;

/// <summary>WP-1.9: the events of a run and its result as types (design 04, sections 7.1 and 7.3): each kind's wire name, the stable identifier
/// of a stored event, the transient deltas, and the totals of a result.</summary>
[Trait("Category", "Unit")]
public sealed class RunEventTests
{
    private static readonly RunId Run = RunId.Parse("01942f1e-2c4b-7d1a-9b3e-5f6a7b8c9d0e");
    private static readonly DateTimeOffset At = new(2026, 12, 23, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_stored_event_is_identified_by_its_run_and_sequence_and_a_transient_one_has_no_identifier()
    {
        var started = new StepStartedEvent { Run = Run, RootRun = Run, Agent = "support", Step = 0, At = At };

        started.Id.Should().BeEmpty("the host has not given it a sequence");
        (started with { Sequence = 7 }).Id.Should().Be($"{Run}:7");
        new ContentDeltaEvent { Run = Run, RootRun = Run, Agent = "support", At = At, Text = "Hel" }.Should().Match<RunEvent>(e => e.IsTransient && e.Id.Length == 0);
        started.IsTransient.Should().BeFalse();
        started.SchemaVersion.Should().Be(1);
    }

    [Fact]
    public void Each_kind_has_the_wire_name_of_design_04()
    {
        RunEvent[] events =
        [
            new RunStartedEvent { Run = Run, RootRun = Run, Agent = "a", At = At, AgentVersion = "1", Session = SessionId.Parse("01942f1e-2c4b-7d1a-9b3e-5f6a7b8c9d0f") },
            new RunResumedEvent { Run = Run, RootRun = Run, Agent = "a", At = At },
            new RunSuspendedEvent { Run = Run, RootRun = Run, Agent = "a", At = At, Status = RunStatus.Suspended },
            new StepStartedEvent { Run = Run, RootRun = Run, Agent = "a", At = At },
            new StepCompletedEvent { Run = Run, RootRun = Run, Agent = "a", At = At, Usage = StepUsage.Unknown },
            new ContentDeltaEvent { Run = Run, RootRun = Run, Agent = "a", At = At, Text = "t" },
            new ReasoningDeltaEvent { Run = Run, RootRun = Run, Agent = "a", At = At, Text = "r" },
            new ModelCompletedEvent { Run = Run, RootRun = Run, Agent = "a", At = At, Usage = StepUsage.Unknown },
            new ToolStartedEvent { Run = Run, RootRun = Run, Agent = "a", At = At, CallId = "c1", Tool = "t", Risk = Tools.ToolRisk.ReadOnly, ArgumentsSha256 = "00" },
            new ToolCompletedEvent { Run = Run, RootRun = Run, Agent = "a", At = At, CallId = "c1", Tool = "t", Outcome = ToolCallOutcome.Succeeded },
            new ApprovalRequestedEvent { Run = Run, RootRun = Run, Agent = "a", At = At, RequestId = "r" },
            new ApprovalDecidedEvent { Run = Run, RootRun = Run, Agent = "a", At = At, RequestId = "r", Decision = ApprovalDecision.Approved, DecidedBy = "ana" },
            new InputRequestedEvent { Run = Run, RootRun = Run, Agent = "a", At = At, RequestId = "q" },
            new InputReceivedEvent { Run = Run, RootRun = Run, Agent = "a", At = At, RequestId = "q", AnsweredBy = "ana" },
            new EventsDroppedEvent { Run = Run, RootRun = Run, Agent = "a", At = At, FirstDropped = 1, LastDropped = 4 },
        ];

        events.Select(e => e.Type).Should().Equal("run.started", "run.resumed", "run.suspended", "step.started", "step.completed", "content.delta", "reasoning.delta",
            "model.completed", "tool.started", "tool.completed", "approval.requested", "approval.decided", "input.requested", "input.received", "events.dropped");
        events.Where(e => e.IsTransient).Select(e => e.Type).Should().Equal("content.delta", "reasoning.delta", "events.dropped");
    }

    [Theory]
    [InlineData(RunStatus.Completed, RunEndReason.Completed, "run.completed")]
    [InlineData(RunStatus.Failed, RunEndReason.StepLimit, "run.failed")]
    [InlineData(RunStatus.Cancelled, RunEndReason.Cancelled, "run.cancelled")]
    public void The_last_event_is_named_after_the_terminal_status(RunStatus status, RunEndReason reason, string type)
    {
        new RunEndedEvent { Run = Run, RootRun = Run, Agent = "a", At = At, Status = status, Reason = reason, Usage = UsageTotals.None }.Type.Should().Be(type);
    }

    [Fact]
    public void A_result_keeps_copies_of_its_lists_and_totals_add_input_and_output()
    {
        var calls = new List<RunModelCall> { new() { Step = 0, Agent = "a", Usage = new StepUsage { InputTokens = 3 }, StartedAt = At, RespondedAt = At } };
        var result = new RunResult
        {
            Run = Run,
            Status = RunStatus.Completed,
            EndReason = RunEndReason.Completed,
            ModelCalls = calls,
            Usage = new UsageTotals { InputTokens = 30, OutputTokens = 7 },
            Events = AsyncEnumerable.Empty<RunEvent>(),
        };
        calls.Clear();

        result.ModelCalls.Should().ContainSingle("the result does not change with the list it was given");
        result.Usage.TotalTokens.Should().Be(37);
        result.Messages.Should().BeEmpty();
    }

    [Fact]
    public void A_start_request_and_a_state_carry_what_design_08_names()
    {
        var start = new RunHostStartRequest(Run, new TenantId("acme"), "support", "1", "user:ana", RunStartMode.Detached, null);
        var state = new RunHostState(Run, RunStatus.WaitingForApproval, At, "in-process/x/run", 4, [new PendingRequest("r", PendingRequestKind.Approval)]);

        JsonSerializer.Deserialize<RunHostStartRequest>(JsonSerializer.Serialize(start)).Should().Be(start);
        (state.Pending.Single().RequestId, new RunHostDescriptor("in-process", false, RunHostCapabilities.OperatorSuspend | RunHostCapabilities.Erase).Durable).Should().Be(("r", false));
    }
}
