using Prism.Studio.Apps;
using Prism.Studio.Kernel;
using Prism.Studio.Operate.Inbox;
using Prism.Studio.Testing;
using Prism.Studio.Workspaces.Policy;
using static Prism.Studio.Operate.Tests.InboxRig;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.2: a builder's own test run is answered in the test pane whatever the assignment says, recorded as such, and forbidden where
/// policy says so.</summary>
public sealed class SelfTestDecisionTests
{
    [Fact]
    public async Task A_builder_decides_the_approval_of_their_own_test_and_it_is_recorded_as_such()
    {
        var rig = new InboxRig();
        var (_, instance) = await rig.FlowAsync(new FakeWorkflow("claims", "1.0.0") { ApprovalAssignees = ["group:finance"] }, "run_t", by: "user:bea", mode: RunMode.Test);
        var bea = Member("user:bea");
        var item = (await rig.ListAsync(bea)).Value.Items.Single();
        (item.CanDecide, item.OwnTest).Should().Be((true, true));
        (await rig.ListAsync(Member("user:sam"))).Value.Items.Single().CanDecide.Should().BeFalse("it is not sam's test and sam is not in finance");

        (await rig.AsAsync(bea, s => s.DecideAsync(item.Id, new DecisionBody { Decision = "approve" }, Ct))).IsSuccess.Should().BeTrue();
        (await rig.Runs.GetAsync(bea, instance, Ct))!.Status.Should().Be("Completed");

        var (agentRun, agentItem) = await OwnAgentTestAsync(rig, bea);
        (await rig.AsAsync(bea, s => s.DecideAsync(agentItem, new DecisionBody { Decision = "approve" }, Ct))).IsSuccess.Should().BeTrue();
        rig.Audit.Entries.Select(e => (e.Action, e.TargetId)).Should().Equal(("studio.inbox.own_test_decided", "run_t"), ("studio.inbox.own_test_decided", agentRun.Value));
        rig.Audit.Entries.Last().Details!["item"].Should().Be(agentItem);
        instance.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task Where_policy_forbids_it_the_builder_decides_their_own_test_only_as_anyone_else()
    {
        var rig = new InboxRig();
        rig.Policy.Current = new WorkspacePolicy { BuildersMayDecideOwnTests = false };
        var bea = Member("user:bea");
        var (_, item) = await OwnAgentTestAsync(rig, bea);
        var listed = (await rig.ListAsync(bea)).Value.Items.Single();
        (listed.CanDecide, listed.OwnTest).Should().Be((false, true));
        (await rig.AsAsync(bea, s => s.DecideAsync(item, new DecisionBody { Decision = "approve" }, Ct))).Error!.Code.Should().Be(StudioErrors.InboxNotAssigned);
    }

    [Fact]
    public async Task A_live_run_a_builder_started_is_decided_by_its_assignees_only()
    {
        var rig = new InboxRig();
        var bea = Member("user:bea");
        await rig.AgentAsync(new FakeAgent("refunds", "v1") { ApprovalAssignees = ["group:finance"] }, "run_live", by: "user:bea");
        var item = (await rig.ListAsync(bea)).Value.Items.Single();
        (item.CanDecide, item.OwnTest).Should().Be((false, false));
    }

    private static async Task<(RunId Run, string Item)> OwnAgentTestAsync(InboxRig rig, Principal bea)
    {
        var run = await rig.AgentAsync(new FakeAgent("refunds-test", "v1") { ApprovalAssignees = ["group:finance"] }, "run_own", by: "user:bea", mode: RunMode.Test);
        var item = (await rig.ListAsync(bea)).Value.Items.Single(i => i.RunId == run.Value);
        return (run, item.Id);
    }
}
