using Prism.Agents.Approvals;
using Prism.Agents.Audit;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Testing;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.8, <c>ApproverAuthorizationTests</c> (design 08, section 4.3; HIL-7): a decision through <c>IRunControl</c> on the Prism AI
/// Workflow host is refused for a caller without <c>approvals.decide</c>, for one outside the approver set and, where duties are separated, for
/// the user the run acts for; each refusal is audited and changes nothing.</summary>
[Trait("Category", "Component")]
public sealed class ApproverAuthorizationTests
{
    [Fact]
    public async Task A_decision_is_refused_without_the_permission_outside_the_approver_set_and_for_the_runs_own_user_and_nothing_changes()
    {
        await using var rig = await AgentRig.StartAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("cust-1", "group:leads").SeparateFromRequester()));
        var handle = await rig.StartRunAsync();
        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();

        var noPermission = async () => await rig.Control.DecideAsync(Callers.Of("sam", [Permissions.RunsRead], "leads"), handle.Id, request.RequestId, ApprovalOutcome.Approve("sam"), Runs.Ct);
        var outsider = async () => await rig.Control.DecideAsync(Callers.Of("mallory"), handle.Id, request.RequestId, ApprovalOutcome.Approve("mallory"), Runs.Ct);
        var self = async () => await rig.Control.DecideAsync(Callers.Of("cust-1"), handle.Id, request.RequestId, ApprovalOutcome.Approve("cust-1"), Runs.Ct);

        await noPermission.Should().ThrowAsync<PermissionDeniedException>();
        (await outsider.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ApprovalDecisionRefused);
        (await self.Should().ThrowAsync<AgentException>()).Which.Error.Message.Should().Contain("acts for");
        rig.Audit.Drafts.Where(a => a.Action == AuditActions.ApprovalDecisionRefused).Select(a => a.ActorId).Should().BeEquivalentTo(["mallory", "cust-1"]);
        (await rig.StateAsync(handle.Id, _ => true)).Status.Should().Be(RunStatus.WaitingForApproval, "a refused decision changes nothing");
        (await rig.CallAsync(handle.Id, "c1")).Decision.Should().BeNull();
        rig.Refund.Calls.Should().BeEmpty();

        await rig.Control.DecideAsync(Callers.Of("sam", null, "leads"), handle.Id, request.RequestId, ApprovalOutcome.Approve("sam"), Runs.Ct);
        (await rig.ResultAsync(handle)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task Prism_AI_Workflow_refuses_the_runs_own_user_when_the_host_is_called_directly()
    {
        await using var rig = await AgentRig.StartAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:cust-1", "user:lead").SeparateFromRequester()));
        var handle = await rig.StartRunAsync();
        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();

        var self = async () => await rig.Host.AnswerAsync(Runs.Tenant, handle.Id, new RequestAnswer(request.RequestId, ApprovalOutcome.Approve("user:cust-1"), null, "user:cust-1",
            DateTimeOffset.UtcNow), Runs.Ct);

        (await self.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ApprovalDecisionRefused, "user:cust-1 and cust-1 are one principal");
        await rig.Host.AnswerAsync(Runs.Tenant, handle.Id, new RequestAnswer(request.RequestId, ApprovalOutcome.Approve("lead"), null, "lead", DateTimeOffset.UtcNow), Runs.Ct);
        (await rig.ResultAsync(handle)).Status.Should().Be(RunStatus.Completed);
    }
}

/// <summary>WP-4.8, <c>ApprovalExpiryTests</c> (design 08, section 4.4; HIL-5): on the Prism AI Workflow host, whose expiry runs on the system
/// clock, each action on expiry: a rejection the model reads, the end of the run with <c>approval.expired</c>, and an approval where the
/// deployment allows it.</summary>
[Trait("Category", "Component")]
public sealed class ApprovalExpiryTests
{
    private static Task<AgentRig> RigAsync(ApprovalExpiryAction action, bool allowApprove = false) =>
        AgentRig.StartAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead").ExpiresAfter(TimeSpan.FromSeconds(1)).OnExpiry(action)),
            o => o.Agents += a => a.Approvals.AllowApproveOnExpiry = allowApprove);

    [Fact]
    public async Task An_expiry_that_rejects_is_a_result_the_model_reads()
    {
        await using var rig = await RigAsync(ApprovalExpiryAction.Reject);
        var handle = await rig.StartRunAsync();

        var result = await rig.ResultAsync(handle);

        result.Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().BeEmpty();
        var call = await rig.CallAsync(handle.Id, "c1");
        (call.Decision, call.DecidedBy).Should().Be((ToolDecisionKind.Expired, AgentTurnExecutor.ExpiryDecider), "an expiry is recorded as the in-process host records it");
        (await rig.ToolResultsAsync(handle)).Should().ContainSingle().Which.Should().Contain("the approval expired");
    }

    [Fact]
    public async Task An_expiry_that_ends_the_run_ends_it_with_approval_expired()
    {
        await using var rig = await RigAsync(ApprovalExpiryAction.EndRun);
        var handle = await rig.StartRunAsync();

        var result = await rig.ResultAsync(handle);

        (result.Status, result.EndReason, result.Error?.Code).Should().Be((RunStatus.Failed, RunEndReason.ApprovalExpired, AgentErrorCodes.ApprovalExpired));
        rig.Refund.Calls.Should().BeEmpty();
    }

    [Fact]
    public async Task An_expiry_approves_only_where_the_deployment_allows_it()
    {
        await using var rig = await RigAsync(ApprovalExpiryAction.Approve, allowApprove: true);
        var handle = await rig.StartRunAsync();

        (await rig.ResultAsync(handle)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task A_decision_that_races_expiry_applies_once()
    {
        await using var rig = await RigAsync(ApprovalExpiryAction.Reject);
        var handle = await rig.StartRunAsync();
        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();
        await Task.Delay(TimeSpan.FromMilliseconds(900), Runs.Ct);

        try
        {
            await rig.Control.DecideAsync(Callers.Of("lead"), handle.Id, request.RequestId, ApprovalOutcome.Approve("lead"), Runs.Ct);
        }
        catch (AgentException e) when (e.Error.Code is AgentErrorCodes.RunNotWaiting or AgentErrorCodes.RunAlreadyAnswered or AgentErrorCodes.RunAlreadyEnded)
        {
            // The expiry came first.
        }

        (await rig.ResultAsync(handle)).Status.Should().Be(RunStatus.Completed);
        var call = await rig.CallAsync(handle.Id, "c1");
        rig.Refund.Calls.Count.Should().Be(call.Decision == ToolDecisionKind.Approved ? 1 : 0, "one of the two applied, never both");
    }
}

/// <summary>WP-4.8, <c>QuorumAndEscalationTests</c> (design 08, section 4.4; HIL-8): on the Prism AI Workflow host, a quorum of two of three
/// runs the call after the second approval and names both; one rejection rejects at once; and an escalation offers the request to the
/// escalation approvers as well, once, and is audited as <c>approval.escalated</c>.</summary>
[Trait("Category", "Component")]
public sealed class QuorumAndEscalationTests
{
    [Fact]
    public async Task Two_of_three_approve_and_the_call_runs_after_the_second_with_both_named()
    {
        await using var rig = await AgentRig.StartAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("a", "b", "c").RequireApprovers(2)));
        var handle = await rig.StartRunAsync();
        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();

        await rig.Control.DecideAsync(Callers.Of("a"), handle.Id, request.RequestId, ApprovalOutcome.Approve("a"), Runs.Ct);
        await rig.Control.DecideAsync(Callers.Of("a"), handle.Id, request.RequestId, ApprovalOutcome.Approve("a"), Runs.Ct);
        await Task.Delay(200, Runs.Ct);
        rig.Refund.Calls.Should().BeEmpty("the same approver cannot count twice");
        await rig.Control.DecideAsync(Callers.Of("b"), handle.Id, request.RequestId, ApprovalOutcome.Approve("b"), Runs.Ct);

        (await rig.ResultAsync(handle)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().ContainSingle();
        (await rig.CallAsync(handle.Id, "c1")).DecidedBy!.Split(',').Should().BeEquivalentTo(["a", "b"]);
    }

    [Fact]
    public async Task An_escalation_adds_the_escalation_approvers_once_and_is_audited()
    {
        await using var rig = await AgentRig.StartAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("lead").ExpiresAfter(TimeSpan.FromSeconds(3)).EscalateTo("boss")));
        var handle = await rig.StartRunAsync();
        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();
        var early = async () => await rig.Host.AnswerAsync(Runs.Tenant, handle.Id, new RequestAnswer(request.RequestId, ApprovalOutcome.Approve("boss"), null, "boss", DateTimeOffset.UtcNow), Runs.Ct);
        (await early.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ApprovalDecisionRefused, "the escalation approvers decide only after the escalation");

        await Runs.UntilAsync(() => Task.FromResult(rig.Audit.Drafts.ToList()), drafts => drafts.Any(d => d.Action == AuditActions.ApprovalEscalated));
        (await rig.StateAsync(handle.Id, _ => true)).Pending.Single().Approval!.Approvers.Assignees.Should().BeEquivalentTo(["lead", "boss"]);
        await rig.Control.DecideAsync(Callers.Of("boss"), handle.Id, request.RequestId, ApprovalOutcome.Approve("boss"), Runs.Ct);

        (await rig.ResultAsync(handle)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().ContainSingle();
        rig.Audit.Drafts.Should().ContainSingle(d => d.Action == AuditActions.ApprovalEscalated).Which.ActorKind.Should().Be(AuditActorKinds.System);

        // The escalation is a run event too, from the approval.escalated that Prism AI Workflow stores (design 08, section 4.4).
        var escalated = (await Runs.EventsAsync(rig.Host, handle.Id)).Select(e => e.Event).OfType<Events.ApprovalEscalatedEvent>().Should().ContainSingle().Subject;
        (escalated.RequestId, escalated.Step).Should().Be((request.RequestId, 0));
        escalated.EscalatedTo.Should().BeEquivalentTo(["lead", "boss"]);
        escalated.ExpiresAt.Should().NotBeNull();
    }
}
