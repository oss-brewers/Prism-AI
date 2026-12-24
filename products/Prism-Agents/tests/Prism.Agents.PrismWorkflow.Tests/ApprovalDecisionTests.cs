using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.7, <c>ApprovalDecisionTests</c> (design 08, section 4.2; HIL-2, HIL-3): on the Prism AI Workflow host, a decision made through
/// <c>IRunControl</c> is applied to the call that waited: an approval runs it with its journalled arguments; an approval with an edit runs it
/// with the edit the journal keeps, which Prism AI Workflow names only by its hash; an edit that fails the tool's schema is refused; a rejection
/// is a result the model reads, and the run goes on; and each call of a step is decided on its own.</summary>
[Trait("Category", "Component")]
public sealed class ApprovalDecisionTests
{
    private static readonly System.Security.Claims.ClaimsPrincipal Lead = Callers.Of("lead");

    private static Task<AgentRig> RigAsync(Action<Definition.ApprovalRuleBuilder> rule, params ScriptedResponse[] script) =>
        AgentRig.StartAsync(script.Length > 0 ? script : [ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => rule(r.ForTool("refund_order"))));

    [Fact]
    public async Task Approve_runs_the_call_with_its_journalled_arguments()
    {
        await using var rig = await RigAsync(r => r.AssignTo("user:lead"));
        var handle = await rig.StartRunAsync();
        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();

        await rig.Control.DecideAsync(Lead, handle.Id, request.RequestId, ApprovalOutcome.Approve("ignored"), Runs.Ct);

        (await rig.ResultAsync(handle)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().ContainSingle().Which.Arguments["number"]!.ToString().Should().Be("42");
        var call = await rig.CallAsync(handle.Id, "c1");
        (call.Decision, call.DecidedBy).Should().Be((ToolDecisionKind.Approved, "lead"), "the decision is recorded as the caller's");
        var audit = rig.Audit.Drafts.ToList();
        audit.Should().ContainSingle(a => a.Action == AuditActions.ApprovalRequested).Which.Should()
            .Match<AuditRecordDraft>(a => a.ActorKind == AuditActorKinds.Agent && a.TargetId == request.RequestId && a.Run == handle.Id);
        audit.Should().Contain(a => a.Action == AuditActions.ApprovalDecision && a.Outcome == AuditOutcomes.Succeeded && a.ActorId == "lead");
    }

    [Fact]
    public async Task Approve_with_modified_arguments_runs_the_modified_call_and_Prism_AI_Workflow_keeps_only_their_hash()
    {
        await using var rig = await RigAsync(r => r.AssignTo("user:lead").AllowEdit());
        var handle = await rig.StartRunAsync();
        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();
        var edit = JsonElement.Parse("""{"number":"43"}""");

        var hash = await rig.Control.ProposeArgumentsAsync(Lead, handle.Id, request.RequestId, edit, Runs.Ct);
        (await rig.CallAsync(handle.Id, "c1")).ProposedArgumentsSha256.Should().Be(hash, "the proposal is kept with the call");
        await rig.Control.DecideAsync(Lead, handle.Id, request.RequestId, ApprovalOutcome.ApproveWithEdit("lead", edit), Runs.Ct);

        (await rig.ResultAsync(handle)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().ContainSingle().Which.Arguments["number"]!.ToString().Should().Be("43", "what ran is what was approved");
        var call = await rig.CallAsync(handle.Id, "c1");
        call.EffectiveArguments!.Value.GetProperty("number").GetString().Should().Be("43");
        (call.ProposedArguments, call.ProposedArgumentsSha256).Should().Be((null, null), "the proposal served its decision");
        call.ArgumentsEditedByApprover.Should().BeTrue();
        call.Result!.Value.GetProperty("approval").GetString().Should().Contain("An approver changed the arguments", "the model reads that an approver changed them");
        call.Result!.Value.GetProperty("arguments").GetProperty("number").GetString().Should().Be("43");
        var approval = (await rig.Stores.Approvals.ListForInstanceAsync((await Runs.InstanceAsync(rig.Stores, handle.Id)).InstanceId, Runs.Ct)).Single();
        var decisions = await rig.Stores.Approvals.GetDecisionsAsync(approval.ApprovalId, Runs.Ct);
        var stored = decisions.Single().ModifiedInputJson!;
        stored.Should().Contain(hash).And.NotContain("43\"", "Prism AI Workflow keeps the hash of the edit, never the edit");
    }

    [Fact]
    public async Task Modified_arguments_that_fail_screening_are_refused_and_change_nothing()
    {
        await using var rig = await RigAsync(r => r.AssignTo("user:lead").AllowEdit());
        var handle = await rig.StartRunAsync();
        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();

        var invalid = async () => await rig.Control.DecideAsync(Lead, handle.Id, request.RequestId, ApprovalOutcome.ApproveWithEdit("lead", JsonElement.Parse("""["43"]""")), Runs.Ct);

        (await invalid.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.ToolArgumentsInvalid);
        (await rig.StateAsync(handle.Id, _ => true)).Status.Should().Be(RunStatus.WaitingForApproval);
        await rig.Control.DecideAsync(Lead, handle.Id, request.RequestId, ApprovalOutcome.Approve("lead"), Runs.Ct);
        (await rig.ResultAsync(handle)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().ContainSingle().Which.Arguments["number"]!.ToString().Should().Be("42");
    }

    [Fact]
    public async Task A_decision_that_names_an_edit_the_journal_does_not_keep_is_a_rejection()
    {
        await using var rig = await RigAsync(r => r.AssignTo("user:lead").AllowEdit());
        var handle = await rig.StartRunAsync();
        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();
        var instance = await Runs.InstanceAsync(rig.Stores, handle.Id);
        var approval = (await rig.Stores.Approvals.ListForInstanceAsync(instance.InstanceId, Runs.Ct)).Single();

        // A decision made in Prism AI Workflow's own queue with arguments of its own: the turn never runs what the journal does not keep.
        var result = await rig.Process.Services.GetRequiredService<Prism.Workflows.Core.IApprovalService>().ApplyDecisionAsync(approval.ApprovalId,
            new Prism.Workflows.Core.ApprovalDecisionInput
            {
                Decision = Prism.Workflows.Abstractions.ApprovalOutcomeKind.ApproveWithModification,
                DeciderIdOverride = "lead",
                ModifiedInput = JsonElement.Parse("""{"number":"99"}"""),
            }, Callers.Of("lead"), Runs.Tenant.Value, Runs.Ct);
        result.Kind.Should().Be(Prism.Workflows.Abstractions.DecisionResultKind.Accepted);

        (await rig.ResultAsync(handle)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().BeEmpty();
        var call = await rig.CallAsync(handle.Id, "c1");
        (call.Decision, call.DecisionReason).Should().Be((ToolDecisionKind.Rejected,
            "The approval named an edit of the arguments that the journal does not keep, so it is taken as a rejection."));
        request.RequestId.Should().Be(call.ApprovalRef);
    }

    [Fact]
    public async Task Reject_returns_a_denial_that_the_model_reads_and_the_run_continues()
    {
        await using var rig = await RigAsync(r => r.AssignTo("user:lead"));
        var handle = await rig.StartRunAsync();
        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();

        await rig.Control.DecideAsync(Lead, handle.Id, request.RequestId, ApprovalOutcome.Reject("lead", "Not for this customer."), Runs.Ct);

        var result = await rig.ResultAsync(handle);
        (result.Status, result.Output).Should().Be((RunStatus.Completed, "Done."), "a rejection does not end the run (HIL-2)");
        rig.Refund.Calls.Should().BeEmpty();
        var call = await rig.CallAsync(handle.Id, "c1");
        (call.Decision, call.DecidedBy, call.DecisionReason).Should().Be((ToolDecisionKind.Rejected, "lead", "Not for this customer."));
        (await rig.ToolResultsAsync(handle)).Should().ContainSingle().Which.Should().Contain("rejected by lead").And.Contain("Not for this customer.",
            "the model reads the rejection and its comment");
    }

    [Fact]
    public async Task Two_calls_in_one_step_are_decided_each_on_its_own_and_only_the_approved_one_runs()
    {
        await using var rig = await RigAsync(r => r.AssignTo("user:lead"),
            ScriptedSteps.ToolCalls(("refund_order", new { number = "42" }, "c1"), ("refund_order", new { number = "43" }, "c2")), ScriptedSteps.Answer("Done."));
        var handle = await rig.StartRunAsync();
        var parked = await rig.StateAsync(handle.Id, s => s.Status == RunStatus.WaitingForApproval && s.Pending.Count == 2);

        await rig.Control.DecideAsync(Lead, handle.Id, parked.Pending[0].RequestId, ApprovalOutcome.Approve("lead"), Runs.Ct);
        await Task.Delay(200, Runs.Ct);
        rig.Refund.Calls.Should().BeEmpty("no call of the step runs until every decision of the step is in");
        await rig.Control.DecideAsync(Lead, handle.Id, parked.Pending[1].RequestId, ApprovalOutcome.Reject("lead", "One is enough."), Runs.Ct);

        (await rig.ResultAsync(handle)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().ContainSingle().Which.Arguments["number"]!.ToString().Should().Be("42");
        ((await rig.CallAsync(handle.Id, "c1")).Decision, (await rig.CallAsync(handle.Id, "c2")).Decision).Should().Be((ToolDecisionKind.Approved, ToolDecisionKind.Rejected));
    }
}
