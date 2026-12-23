using System.Text.Json;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Tests.Runtime;

/// <summary>WP-1.5: the decisions of <see cref="StepReplayPlanner"/>, row by row of the replay table of design 04, section 5.4, on journal
/// views made by hand; the component cases of <see cref="StepReplayTests"/> reach the same rows through a real journal.</summary>
[Trait("Category", "Unit")]
public sealed class StepReplayPlannerTests
{
    private static readonly TenantId Tenant = new("acme");
    private static readonly RunId Run = RunId.Parse("01942f1e-2c4b-7d1a-9b3e-5f6a7b8c9d0e");

    [Fact]
    public void A_step_stands_fresh_replayed_waiting_or_committed()
    {
        var run = Record(nextStep: 2);

        StepReplayPlanner.Enter(run, 1, null).Should().Be(StepStanding.Committed, "a step behind the run's next is committed, whatever is read for it");
        StepReplayPlanner.Enter(run, 2, null).Should().Be(StepStanding.Fresh);
        StepReplayPlanner.Enter(run, 2, Step(Call(ToolCallState.Completed))).Should().Be(StepStanding.Replay);
        StepReplayPlanner.Enter(run, 2, Step(Call(ToolCallState.Proposed, ToolVerdict.Approval))).Should().Be(StepStanding.Waiting);
        StepReplayPlanner.Enter(run, 2, Step(Call(ToolCallState.Proposed, ToolVerdict.Approval, ToolDecisionKind.Approved))).Should().Be(StepStanding.Replay);
        StepReplayPlanner.Enter(run, 2, Step(Call(ToolCallState.Completed)) with { State = StepState.Committed }).Should().Be(StepStanding.Committed);
    }

    [Fact]
    public void Only_calls_that_need_a_decision_and_have_none_wait_in_their_order()
    {
        var step = Step(
            Call(ToolCallState.Proposed, ToolVerdict.Approval, id: "c3", ordinal: 2),
            Call(ToolCallState.Proposed, id: "c1", ordinal: 0),
            Call(ToolCallState.Proposed, ToolVerdict.Approval, id: "c2", ordinal: 1),
            Call(ToolCallState.Rejected, ToolVerdict.Approval, ToolDecisionKind.Rejected, id: "c4", ordinal: 3),
            Call(ToolCallState.Proposed, ToolVerdict.Approval, ToolDecisionKind.Approved, id: "c5", ordinal: 4));

        StepReplayPlanner.Waiting(step).Select(c => c.CallId).Should().Equal("c2", "c3");
    }

    [Theory]
    [InlineData(ToolCallState.Completed, ToolVerdict.Allow, null, "ReturnResult")]
    [InlineData(ToolCallState.Failed, ToolVerdict.Allow, null, "ReturnResult")]
    [InlineData(ToolCallState.Denied, ToolVerdict.Deny, null, "ReturnDenial")]
    [InlineData(ToolCallState.Proposed, ToolVerdict.Deny, null, "ReturnDenial")]
    [InlineData(ToolCallState.Rejected, ToolVerdict.Approval, ToolDecisionKind.Rejected, "ReturnRejection")]
    [InlineData(ToolCallState.Proposed, ToolVerdict.Approval, ToolDecisionKind.Expired, "ReturnRejection")]
    [InlineData(ToolCallState.Proposed, ToolVerdict.Approval, null, "ReturnRejection")]
    [InlineData(ToolCallState.Proposed, ToolVerdict.Approval, ToolDecisionKind.Approved, "Execute")]
    [InlineData(ToolCallState.Started, ToolVerdict.Approval, ToolDecisionKind.Approved, "Execute")]
    [InlineData(ToolCallState.Proposed, ToolVerdict.Allow, null, "Execute")]
    [InlineData(ToolCallState.Started, ToolVerdict.Allow, null, "Execute")]
    public void Each_call_is_returned_its_record_or_executed(ToolCallState state, ToolVerdict verdict, ToolDecisionKind? decision, string expected)
    {
        StepReplayPlanner.Plan(Call(state, verdict, decision)).Should().Be(Enum.Parse<CallAction>(expected));
    }

    private static RunRecord Record(int nextStep) => new()
    {
        Tenant = Tenant,
        Id = Run,
        RootRun = Run,
        Session = SessionId.Parse("01942f1e-2c4b-7d1a-9b3e-5f6a7b8c9d0f"),
        AgentName = "support",
        AgentVersion = "1",
        ConfigHash = "hash",
        Limits = RunLimits.Default,
        Status = RunStatus.Running,
        StatusAt = DateTimeOffset.UnixEpoch,
        CreatedAt = DateTimeOffset.UnixEpoch,
        NextStep = nextStep,
    };

    private static StepRecord Step(params ToolCallView[] calls) => new()
    {
        Tenant = Tenant,
        Run = Run,
        Index = 2,
        State = StepState.Responded,
        Response = new ModelResponseRecord { AgentName = "support", Response = JsonElement.Parse("{}"), StartedAt = DateTimeOffset.UnixEpoch, RespondedAt = DateTimeOffset.UnixEpoch },
        ResponseSha256 = "sha",
        Calls = calls,
    };

    private static ToolCallView Call(ToolCallState state, ToolVerdict verdict = ToolVerdict.Allow, ToolDecisionKind? decision = null, string id = "c1", int ordinal = 0) => new()
    {
        Tenant = Tenant,
        Run = Run,
        Step = 2,
        CallId = id,
        Ordinal = ordinal,
        Tool = "refund_order",
        Arguments = JsonElement.Parse("{}"),
        ArgumentsSha256 = "sha",
        Verdict = verdict,
        Decision = decision,
        State = state,
    };
}
