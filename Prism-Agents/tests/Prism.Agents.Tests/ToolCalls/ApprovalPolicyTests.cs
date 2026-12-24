using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tools.Pipeline;
using static Prism.Agents.Tests.Runtime.Steppers;
using StoredVerdict = Prism.Agents.Storage.ToolVerdict;
using ToolVerdict = Prism.Agents.Tools.Pipeline.ToolVerdict;

namespace Prism.Agents.Tests.ToolCalls;

/// <summary>WP-2.2: the seam of the approval policy (design 06, section 3; design 08, section 4.1; HIL-1). A stub policy that names a tool makes
/// its call wait for approval; without a policy, and without a rule of the agent's, every allowed call runs. The policy itself is WP-4.6's.</summary>
[Trait("Category", "Component")]
public sealed partial class ApprovalPolicyTests
{
    [Fact]
    public async Task The_seam_returns_NeedsApproval_for_a_tool_the_stub_policy_names()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("close_account", new { id = "7" }, "c2")), ScriptedSteps.Answer("Closed.")]);
        rig.Seams().Approvals.Add(new StubStage("the deployment's rules", c => c.Tool == "close_account"
            ? new ToolVerdict.NeedsApproval(new ApprovalNeed(["group:security"], TimeSpan.FromHours(4), "Closing an account needs the security team."))
            : ToolVerdict.Allow.Unchanged));
        var cursor = await rig.StartAsync();

        var outcome = (await rig.RunAsync(cursor)).Single();

        var wait = outcome.Should().BeOfType<StepOutcome.Wait>().Which;
        wait.Requests.Should().ContainSingle().Which.Should().BeEquivalentTo(new PendingRequest($"{cursor.Run}/0/c2", PendingRequestKind.Approval) { Step = 0, CallId = "c2", Tool = "close_account" },
            o => o.Excluding(r => r.Approval));
        wait.Requests[0].Approval!.Approvers.Assignees.Should().Equal("group:security");
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single(c => c.CallId == "c2");
        (call.Verdict, call.VerdictReason).Should().Be((StoredVerdict.Approval, "Closing an account needs the security team."));
        (rig.Find.Calls.Count, rig.Close.Calls.Count).Should().Be((0, 0));

        var approved = new RequestAnswer($"{cursor.Run}/0/c2", ApprovalOutcome.Approve("user:sec-lead"), null, "user:sec-lead", rig.Host.Time.GetUtcNow());
        (await rig.RunAsync(cursor, new TestSegment { Answers = [approved] })).Last().Should().BeOfType<StepOutcome.Finished>();
        (rig.Find.Calls.Count, rig.Close.Calls.Count).Should().Be((1, 1));
    }

    [Fact]
    public async Task Without_a_policy_every_allowed_call_runs()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCalls(("find_order", new { number = "42" }, "c1"), ("refund_order", new { number = "42" }, "c2"), ("close_account", new { id = "7" }, "c3")),
            ScriptedSteps.Answer("Done.")]);
        var cursor = await rig.StartAsync();

        (await rig.RunAsync(cursor)).Last().Should().BeOfType<StepOutcome.Finished>();

        (rig.Find.Calls.Count, rig.Refund.Calls.Count, rig.Close.Calls.Count).Should().Be((1, 1, 1));
        (await rig.StepAsync(cursor, 0))!.Calls.Should().OnlyContain(c => c.Verdict == StoredVerdict.Allow && c.State == ToolCallState.Completed);
        rig.Seams().Approvals.Should().BeEmpty("no stage follows the approval policy until a tenant's overrides join it (WP-4.9)");
    }
}
