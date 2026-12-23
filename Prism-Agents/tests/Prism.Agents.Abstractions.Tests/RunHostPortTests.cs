using System.Text.Json;
using Prism.Agents.Hosting;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Abstractions.Tests;

/// <summary>WP-1.5: the types of the port between a run host and the stepper (design 08, section 1): the cursor a host checkpoints, the
/// outcomes of a step, and a decision on a call that waited.</summary>
[Trait("Category", "Unit")]
public sealed class RunHostPortTests
{
    private static readonly RunId Run = RunId.Parse("01942f1e-2c4b-7d1a-9b3e-5f6a7b8c9d0e");

    [Fact]
    public void A_run_starts_at_step_zero_in_the_current_format_and_each_step_points_at_the_next()
    {
        var start = RunCursor.Start(new TenantId("acme"), Run);

        start.Should().Be(new RunCursor(Run, new TenantId("acme"), 0, RunCursor.CurrentFormatVersion));
        start.Next().Next().Should().Be(start with { Step = 2 });
        (start with { FormatVersion = 0 }).Next().FormatVersion.Should().Be(RunCursor.CurrentFormatVersion, "a cursor is written in the format of the release that writes it");
    }

    [Fact]
    public void A_cursor_round_trips_through_json()
    {
        var cursor = new RunCursor(Run, new TenantId("acme"), 7, RunCursor.CurrentFormatVersion);

        var json = JsonSerializer.Serialize(cursor);

        JsonSerializer.Deserialize<RunCursor>(json).Should().Be(cursor);
        json.Length.Should().BeLessThan(200, "a checkpoint is a few hundred bytes at most");
    }

    [Fact]
    public void Outcomes_are_values()
    {
        var cursor = RunCursor.Start(TenantId.Default, Run);
        IReadOnlyList<PendingRequest> requests = [new PendingRequest("r/0/c1", PendingRequestKind.Approval) { Step = 0, CallId = "c1", Tool = "refund" }];

        new StepOutcome.Continue(cursor.Next()).Should().Be(new StepOutcome.Continue(cursor.Next()));
        new StepOutcome.Wait(cursor, requests).Requests.Single().Should().Be(new PendingRequest("r/0/c1", PendingRequestKind.Approval) { Step = 0, CallId = "c1", Tool = "refund" });
        new StepOutcome.Suspend(cursor, "tenant.suspended").Should().Be(new StepOutcome.Suspend(cursor, "tenant.suspended"));
        new StepOutcome.Superseded(cursor).Should().NotBe(new StepOutcome.Superseded(cursor.Next()));
        var completion = new RunCompletion { Status = Runs.RunStatus.Completed, Reason = Runs.RunEndReason.Completed, Output = "done" };
        new StepOutcome.Finished(completion).Completion.Should().Be(completion with { });
    }

    [Fact]
    public void A_decision_names_who_made_it_and_carries_edited_arguments_only_when_approved_with_an_edit()
    {
        var edited = JsonElement.Parse("""{"amount":10}""");

        ApprovalOutcome.Approve("ana").Should().Be(new ApprovalOutcome(ApprovalDecision.Approved, "ana", null, null));
        ApprovalOutcome.Reject("ana", "too much").Should().Be(new ApprovalOutcome(ApprovalDecision.Rejected, "ana", "too much", null));
        var withEdit = ApprovalOutcome.ApproveWithEdit("ana", edited, "lowered");
        (withEdit.Decision, withEdit.EditedArguments!.Value.GetProperty("amount").GetInt32()).Should().Be((ApprovalDecision.Approved, 10));
        var nobody = () => ApprovalOutcome.Approve(" ");
        nobody.Should().Throw<ArgumentException>();
        new RequestAnswer("r/0/c1", withEdit, null, "ana", DateTimeOffset.UnixEpoch).Approval.Should().Be(withEdit);
    }
}
