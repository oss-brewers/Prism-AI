using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Approvals;
using Prism.Agents.Hosting;
using Prism.Agents.Hosting.InProcess;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Hosting;
using Prism.Agents.Tests.Runtime;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Approvals;

/// <summary>WP-9.4, the security review's findings R-6 and R-7 (T7): on the in-process host a decision that arrives once the request's time is
/// up is refused, even before the timer has taken the action on expiry; and a quorum counts one approval per person, however the decider's name
/// is written.</summary>
[Trait("Category", "Security")]
public sealed class ApproverReviewTests
{
    [Fact]
    public async Task A_decision_after_the_expiry_is_refused_before_the_timer_has_acted()
    {
        await using var rig = await RigAsync([ScriptedSteps.Answer("unused")], runHost: true);
        var time = rig.Host.Time;
        var expires = time.GetUtcNow().AddMinutes(10);
        var entry = new InProcessRun((InProcessRunHost)rig.RunHost(), rig.Host.Tenant, RunId.New(time), time.GetUtcNow());
        var pending = new PendingRequest("r1", PendingRequestKind.Approval)
        {
            Approval = new ApprovalTerms { Subject = "refund_order", Rule = "refunds", Approvers = new ApproverRules { Assignees = ["user:lead"] }, ExpiresAt = expires },
        };
        using var approvals = new InProcessApprovals(entry, [pending], time, new ApprovalsOptions(), null, NullLogger.Instance);

        time.Advance(TimeSpan.FromMinutes(10));
        var late = () => approvals.Decide(new RequestAnswer("r1", ApprovalOutcome.Approve("user:lead"), null, "user:lead", time.GetUtcNow()), requester: null);

        late.Should().Throw<AgentException>().Which.Error.Code.Should().Be(AgentErrorCodes.ApprovalDecisionRefused);
    }

    [Fact]
    public async Task One_person_counts_once_towards_a_quorum_whichever_way_the_name_is_written()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:a", "user:b").RequireApprovers(2)), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(new RunRequest { Agent = "support", Input = [Ask()] }, Ct);
        var request = (await rig.StatusAsync(handle, RunStatus.WaitingForApproval)).Pending.Single();

        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:a"), Ct);
        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("a"), Ct);

        (await rig.StateAsync(handle, _ => true)).Status.Should().Be(RunStatus.WaitingForApproval, "user:a and a are one person");
        rig.Refund.Calls.Should().BeEmpty();
        await handle.DecideAsync(request.RequestId, ApprovalOutcome.Approve("user:b"), Ct);
        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
        rig.Refund.Calls.Should().ContainSingle();
    }
}
