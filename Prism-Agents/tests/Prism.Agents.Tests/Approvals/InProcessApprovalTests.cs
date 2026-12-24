using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Approvals;
using Prism.Agents.Audit;
using Prism.Agents.Definition;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Hosting.InProcess;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Hosting;
using Prism.Agents.Tests.Management;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tests.ToolCalls;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Approvals;

/// <summary>WP-4.11: approvals with the in-process host (design 08, section 4.7; HIL-11). Approve, modify and reject behave as on the durable
/// host; a request expires on the host's clock and takes its action; the approver rules decide who may decide, and how many must agree; and the
/// scripted approver decides inline for tests and samples. Nothing needs a database.</summary>
[Trait("Category", "Component")]
public sealed class InProcessApprovalTests
{
    private static async Task<(Rig Rig, RunHandle Handle, PendingRequest Request)> ParkedAsync(Action<ApprovalRuleBuilder> rule, Action<AgentTestHost.Builder>? host = null,
        RunPrincipal? user = null)
    {
        var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => rule(r.ForTool("refund_order"))), host, runHost: true);
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()], User = user }, Ct);
        var parked = await rig.StatusAsync(handle, RunStatus.WaitingForApproval);
        return (rig, handle, parked.Pending.Single());
    }

    private static async Task<string> ResultTextAsync(Rig rig, RunHandle handle) => await rig.ResultTextAsync(RunCursor.Start(handle.Tenant, handle.Id), "c1");

    [Fact]
    public async Task Approve_runs_the_call_with_its_recorded_arguments()
    {
        var (rig, handle, request) = await ParkedAsync(r => r.AssignTo("user:lead"));
        await using var owned = rig;

        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:lead"), Ct);

        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().ContainSingle().Which.Arguments["number"]!.ToString().Should().Be("42");
        var call = (await rig.StepAsync(RunCursor.Start(handle.Tenant, handle.Id), 0))!.Calls.Single();
        (call.Decision, call.DecidedBy).Should().Be((ToolDecisionKind.Approved, "user:lead"));
        var audit = await rig.Host.AuditAsync();
        audit.Single(r => r.Action == AuditActions.ApprovalRequested).Should().Match<AuditRecord>(r => r.ActorKind == AuditActorKinds.Agent && r.ActorId == "support",
            "the agent raised the request");
        audit.Single(r => r.Action == AuditActions.ApprovalDecision).Should().Match<AuditRecord>(r => r.ActorKind == AuditActorKinds.User && r.ActorId == "user:lead"
            && r.Outcome == AuditOutcomes.Succeeded && r.TargetKind == "approval" && r.TargetId == request.RequestId);
    }

    [Fact]
    public async Task Modify_runs_the_call_with_the_approvers_arguments_where_the_rule_allows_an_edit()
    {
        var (rig, handle, request) = await ParkedAsync(r => r.AssignTo("user:lead").AllowEdit());
        await using var owned = rig;

        await handle.DecideAsync(request.RequestId, ApprovalOutcome.ApproveWithEdit("user:lead", System.Text.Json.JsonElement.Parse("""{"number":"43"}""")), Ct);

        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().ContainSingle().Which.Arguments["number"]!.ToString().Should().Be("43");

        var (strict, strictHandle, strictRequest) = await ParkedAsync(r => r.AssignTo("user:lead"));
        await using var ownedStrict = strict;
        var edit = async () => await strictHandle.DecideAsync(strictRequest.RequestId, ApprovalOutcome.ApproveWithEdit("user:lead", System.Text.Json.JsonElement.Parse("""{"number":"43"}""")), Ct);
        (await edit.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ApprovalDecisionRefused);
        (await strict.StateAsync(strictHandle, _ => true)).Status.Should().Be(RunStatus.WaitingForApproval, "a refused decision changes nothing");
    }

    [Fact]
    public async Task The_model_reads_that_an_approver_changed_the_arguments_and_what_the_call_ran_with()
    {
        var (rig, handle, request) = await ParkedAsync(r => r.AssignTo("user:lead").AllowEdit());
        await using var owned = rig;

        await handle.DecideAsync(request.RequestId, ApprovalOutcome.ApproveWithEdit("user:lead", System.Text.Json.JsonElement.Parse("""{"number":"43"}""")), Ct);

        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
        var call = (await rig.StepAsync(RunCursor.Start(handle.Tenant, handle.Id), 0))!.Calls.Single();
        call.ArgumentsEditedByApprover.Should().BeTrue();
        var result = call.Result!.Value;
        result.GetProperty("approval").GetString().Should().Be(ApprovalTexts.EditedNote);
        result.GetProperty("arguments").GetProperty("number").GetString().Should().Be("43", "the model learns what the call ran with");
        result.TryGetProperty("result", out _).Should().BeTrue("the tool's own result follows the note");
    }

    [Fact]
    public async Task An_approval_without_an_edit_gives_the_model_the_tools_result_alone()
    {
        var (rig, handle, request) = await ParkedAsync(r => r.AssignTo("user:lead").AllowEdit());
        await using var owned = rig;

        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:lead"), Ct);

        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
        var call = (await rig.StepAsync(RunCursor.Start(handle.Tenant, handle.Id), 0))!.Calls.Single();
        call.ArgumentsEditedByApprover.Should().BeFalse();
        (await ResultTextAsync(rig, handle)).Should().NotContain(ApprovalTexts.EditedNote);
    }

    [Fact]
    public async Task Reject_returns_the_rejection_and_its_comment_to_the_model_and_the_run_goes_on()
    {
        var (rig, handle, request) = await ParkedAsync(r => r.AssignTo("user:lead"));
        await using var owned = rig;

        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Reject("user:lead", "Not for this customer."), Ct);

        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().BeEmpty();
        (await ResultTextAsync(rig, handle)).Should().Contain("rejected by user:lead").And.Contain("Not for this customer.");
    }

    [Fact]
    public async Task An_expired_request_is_rejected_with_the_fake_clock()
    {
        var (rig, handle, request) = await ParkedAsync(r => r.AssignTo("user:lead").ExpiresAfter(TimeSpan.FromHours(1)));
        await using var owned = rig;
        request.Approval!.ExpiresAt.Should().Be(rig.Host.Time.GetUtcNow() + TimeSpan.FromHours(1));

        rig.Host.Time.Advance(TimeSpan.FromHours(1));

        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed, "an expiry that rejects is a result the model reads");
        rig.Refund.Calls.Should().BeEmpty();
        (await ResultTextAsync(rig, handle)).Should().Contain("the approval expired");
        var decided = (await rig.RunHost().ReadEventsAsync(handle.Tenant, handle.Id, 0, false, Ct).CollectAsync()).Select(e => e.Event).OfType<ApprovalDecidedEvent>().Single();
        (decided.Decision, decided.DecidedBy).Should().Be((ApprovalDecision.Expired, InProcessApprovals.ExpiryDecider));
        (await rig.Host.AuditAsync()).Single(r => r.Action == AuditActions.ApprovalDecision).Should()
            .Match<AuditRecord>(r => r.ActorKind == AuditActorKinds.System && r.ActorId == InProcessApprovals.ExpiryDecider && r.Outcome == AuditOutcomes.Denied,
                "the host decided an expired request");
    }

    [Fact]
    public async Task An_expired_request_ends_the_run_where_its_rule_says_so()
    {
        var (rig, handle, _) = await ParkedAsync(r => r.AssignTo("user:lead").ExpiresAfter(TimeSpan.FromHours(1)).OnExpiry(ApprovalExpiryAction.EndRun));
        await using var owned = rig;

        rig.Host.Time.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));

        var result = await handle.WaitAsync(Ct);
        (result.Status, result.EndReason, result.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.ApprovalExpired, AgentErrorCodes.ApprovalExpired));
        rig.Refund.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task An_expired_request_is_approved_only_where_the_deployment_allows_it()
    {
        var (rig, handle, _) = await ParkedAsync(r => r.AssignTo("user:lead").ExpiresAfter(TimeSpan.FromHours(1)).OnExpiry(ApprovalExpiryAction.Approve),
            h => h.WithOptions(o => o.Approvals.AllowApproveOnExpiry = true));
        await using var owned = rig;

        rig.Host.Time.Advance(TimeSpan.FromHours(2));

        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task A_decider_who_is_not_an_assignee_is_refused_audited_and_changes_nothing()
    {
        var (rig, handle, request) = await ParkedAsync(r => r.AssignTo("user:lead", "group:support-leads"));
        await using var owned = rig;

        var outsider = async () => await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:mallory"), [], Ct);
        var group = async () => await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:mallory"), ["marketing"], Ct);

        (await outsider.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ApprovalDecisionRefused);
        (await group.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ApprovalDecisionRefused);
        (await rig.Host.AuditAsync()).Where(r => r.Action == AuditActions.ApprovalDecisionRefused).Should().HaveCount(2).And.OnlyContain(r => r.ActorId == "user:mallory");
        (await rig.StateAsync(handle, _ => true)).Status.Should().Be(RunStatus.WaitingForApproval);
        rig.Refund.Calls.Should().BeEmpty();

        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:sam"), ["support-leads"], Ct);
        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed, "a holder of an assignee group may decide");
        rig.Refund.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task The_user_the_run_acts_for_is_refused_where_the_rule_separates_duties()
    {
        var (rig, handle, request) = await ParkedAsync(r => r.AssignTo("user:cust-1", "user:lead").SeparateFromRequester(), user: new RunPrincipal(new UserId("cust-1")));
        await using var owned = rig;

        var self = async () => await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:cust-1"), Ct);

        (await self.Should().ThrowAsync<AgentException>()).Which.Error.Message.Should().Contain("acts for");
        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("lead"), Ct);
        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed, "a name without the user: prefix is the same principal");
    }

    [Fact]
    public async Task A_quorum_counts_each_approver_once_and_one_rejection_rejects()
    {
        var (rig, handle, request) = await ParkedAsync(r => r.AssignTo("user:a", "user:b", "user:c").RequireApprovers(2));
        await using var owned = rig;

        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:a"), Ct);
        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:a"), Ct);
        (await rig.StateAsync(handle, _ => true)).Status.Should().Be(RunStatus.WaitingForApproval, "the same approver cannot count twice");
        rig.Refund.Calls.Should().BeEmpty();
        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:b"), Ct);

        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().ContainSingle("the call runs after the second approval");
        (await rig.StepAsync(RunCursor.Start(handle.Tenant, handle.Id), 0))!.Calls.Single().DecidedBy.Should().Be("user:a,user:b");

        var (other, otherHandle, otherRequest) = await ParkedAsync(r => r.AssignTo("user:a", "user:b", "user:c").RequireApprovers(2));
        await using var ownedOther = other;
        await otherHandle.DecideAsync(otherRequest.RequestId, ApprovalOutcome.Approve("user:a"), Ct);
        await otherHandle.DecideAsync(otherRequest.RequestId, ApprovalOutcome.Reject("user:c", "No."), Ct);
        (await otherHandle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
        other.Refund.Calls.Should().BeEmpty("one rejection rejects at once");
    }

    [Fact]
    public async Task An_escalation_adds_its_approvers_once_and_then_the_request_expires()
    {
        var (rig, handle, request) = await ParkedAsync(r => r.AssignTo("user:lead").ExpiresAfter(TimeSpan.FromHours(1)).EscalateTo("user:boss"));
        await using var owned = rig;
        var early = async () => await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:boss"), Ct);
        (await early.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ApprovalDecisionRefused);

        rig.Host.Time.Advance(TimeSpan.FromHours(1) + TimeSpan.FromMinutes(1));
        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:boss"), Ct);

        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task A_callback_approver_decides_inline_for_tests_and_samples()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.ToolCall("close_account", new { id = "7" }, "c2"), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => r.ForTool("refund_order", "close_account").AssignTo("group:support-leads")), runHost: true);
        rig.Host.Approver.Approve("refund_order").Reject("Accounts stay open.", "close_account");

        var result = await rig.Host.Runner.RunAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);

        result.Status.Should().Be(RunStatus.Completed);
        (rig.Refund.Calls.Count, rig.Close.Calls.Count).Should().Be((1, 0));
        rig.Host.Approver.Requests.Should().BeEquivalentTo(["refund_order", "close_account"]);
        (await rig.ResultTextAsync(RunCursor.Start(rig.Host.Tenant, result.Run), "c2")).Should().Contain("Accounts stay open.");
    }

    [Fact]
    public async Task The_host_states_its_limit()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], runHost: true);

        var descriptor = rig.RunHost().Descriptor;

        (descriptor.Durable, descriptor.Capabilities.HasFlag(RunHostCapabilities.ApproverRules)).Should().Be((false, true), "a pending approval is lost with the process");
    }
}
