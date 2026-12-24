using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Approvals;
using Prism.Agents.Conformance.Hosting;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using Prism.Workflows.Abstractions;
using ApprovalDecision = Prism.Agents.Hosting.ApprovalDecision;
using ApprovalOutcome = Prism.Agents.Hosting.ApprovalOutcome;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.7, <c>DecisionRacesParkTests</c> (design 08, section 4.2; exit criterion 4): a decision is applied exactly once, whoever makes it
/// and however it races the park, a restart or a second decision. On Prism AI Workflow's in-memory stores shared by processes in one test
/// process (the durability tier on persistent stores is WP-4.13's).</summary>
[Trait("Category", "Component")]
public sealed class DecisionRacesParkTests
{
    private static PendingRequest Approval(string id) => new(id, PendingRequestKind.Approval)
    {
        CallId = id,
        Tool = "refund",
        Approval = new ApprovalTerms
        {
            Subject = "tool:refund",
            Rule = "agent:0",
            Approvers = new ApproverRules { Assignees = ["lead"] },
            ExpiresAt = DateTimeOffset.UtcNow.AddHours(1),
        },
    };

    [Fact]
    public async Task A_decision_that_arrives_before_the_instance_has_parked_is_not_lost()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        for (var i = 0; i < 10; i++)
        {
            var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.WaitFor(Approval("r1")), ScriptedAdvance.Finish());

            // The decision lands as soon as the approval exists, before or after the runner parks the instance.
            var instance = await Runs.UntilAsync(() => Runs.InstanceAsync(rig, run), x => x is not null);
            await Runs.UntilAsync(async () => await rig.Approvals.ListForInstanceAsync(instance.InstanceId, Runs.Ct), a => a.Count > 0);
            await process.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve("r1", "lead"), Runs.Ct);

            (await Runs.EndedAsync(process.Host, run)).Status.Should().Be(RunStatus.Completed);
            stepper.Advances(run).Should().HaveCount(2, "the decision resumes the run once");
            stepper.Advances(run)[1].Answers.Should().ContainSingle().Which.Approval!.Decision.Should().Be(ApprovalDecision.Approved);
        }
    }

    [Fact]
    public async Task A_decision_made_while_the_process_that_parked_the_run_is_gone_is_applied_once_on_another()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var first = await rig.StartProcessAsync("a", stepper);
        var run = await Runs.StartAsync(first, stepper, ScriptedAdvance.WaitFor(Approval("r1")), ScriptedAdvance.Finish());
        await Runs.StateAsync(first.Host, run, s => s.Status == RunStatus.WaitingForApproval);
        first.Kill();

        var second = await rig.StartProcessAsync("b", stepper);
        await second.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve("r1", "lead"), Runs.Ct);
        await second.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve("r1", "lead"), Runs.Ct);

        (await Runs.EndedAsync(second.Host, run)).Status.Should().Be(RunStatus.Completed);
        stepper.Advances(run).Should().HaveCount(2, "the decision is applied once");
    }

    [Fact]
    public async Task Of_two_decisions_on_one_approval_the_first_wins_and_the_second_is_refused_with_a_conflict()
    {
        await using var rig = await AgentRig.StartAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("lead", "sam")));
        var handle = await rig.StartRunAsync();
        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();

        await rig.Control.DecideAsync(Callers.Of("lead"), handle.Id, request.RequestId, ApprovalOutcome.Reject("lead", "No."), Runs.Ct);
        await Runs.UntilAsync(() => rig.CallAsync(handle.Id, "c1"), c => c.Decision is not null);
        var second = async () => await rig.Control.DecideAsync(Callers.Of("sam"), handle.Id, request.RequestId, ApprovalOutcome.Approve("sam"), Runs.Ct);

        (await second.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().BeOneOf(AgentErrorCodes.RunAlreadyAnswered, AgentErrorCodes.RunAlreadyEnded);
        (await rig.ResultAsync(handle)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().BeEmpty("the first decision stands");
        (await rig.CallAsync(handle.Id, "c1")).DecidedBy.Should().Be("lead");
    }

    [Fact]
    public async Task No_instance_stays_awaiting_approval_after_its_last_decision()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.WaitFor(Approval("r1"), Approval("r2"), Approval("r3")), ScriptedAdvance.Finish());
        await Runs.StateAsync(process.Host, run, s => s.Status == RunStatus.WaitingForApproval && s.Pending.Count == 3);

        await Task.WhenAll(new[] { "r3", "r1", "r2" }.Select(r => process.Host.AnswerAsync(Runs.Tenant, run, Runs.Approve(r, "lead"), Runs.Ct).AsTask()));

        (await Runs.EndedAsync(process.Host, run)).Status.Should().Be(RunStatus.Completed);
        (await Runs.InstanceAsync(rig, run)).Status.Should().NotBe(InstanceStatus.AwaitingApproval);
        stepper.Advances(run).Should().HaveCount(2, "three decisions resume the run once, after the last");
        stepper.Advances(run)[1].Answers.Select(a => a.RequestId).Should().Equal("r1", "r2", "r3");
    }

    [Fact]
    public async Task A_parked_run_holds_no_lease_and_resumes_when_decided()
    {
        await using var rig = new WorkflowHostRig();
        var stepper = new ScriptedRunStepper();
        var process = await rig.StartProcessAsync("a", stepper);
        var run = await Runs.StartAsync(process, stepper, ScriptedAdvance.WaitFor(Approval("r1")), ScriptedAdvance.Finish());
        await Runs.StateAsync(process.Host, run, s => s.Status == RunStatus.WaitingForApproval);

        var parked = await Runs.UntilAsync(() => Runs.InstanceAsync(rig, run), i => i.Status == InstanceStatus.AwaitingApproval);
        parked.LeaseOwner.Should().BeNull("a run that waits for a person holds no lease (exit criterion 3)");
        await process.Services.GetRequiredService<IRunHost>().AnswerAsync(Runs.Tenant, run, Runs.Approve("r1", "lead"), Runs.Ct);

        (await Runs.EndedAsync(process.Host, run)).Status.Should().Be(RunStatus.Completed);
    }
}
