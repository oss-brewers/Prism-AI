using Prism.Studio.Kernel;
using Prism.Studio.Operate.Inbox;
using Prism.Studio.Publishing;
using Prism.Studio.Testing;
using static Prism.Studio.Operate.Tests.InboxRig;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.2: each kind of item is decided or answered once and resumes its run or applies its change; a step two must approve waits for both.</summary>
public sealed class InboxDecisionTests
{
    [Fact]
    public async Task Each_kind_is_decided_once_and_resumes_its_run_or_applies_its_change()
    {
        var rig = new InboxRig();
        var ana = Member("user:ana", groups: "finance");
        var agent = await rig.AgentAsync(new FakeAgent("refunds", "v1") { ApprovalAssignees = [], Output = "Refunded." }, "run_a");
        var (step, stepInstance) = await rig.FlowAsync(new FakeWorkflow("claims", "1.0.0") { ApprovalAssignees = ["group:finance"] }, "run_b");
        var (asked, askedInstance) = await rig.FlowAsync(new FakeWorkflow("intake", "1.0.0") { Question = "Which order?" }, "run_c");
        var change = new PendingChange(Guid.NewGuid(), "publication", "support", "intake", "user:sam", rig.Time.GetUtcNow()) { CanDecide = true };
        rig.Pending.Items.Add(change);

        var items = (await rig.ListAsync(ana)).Value.Items;
        foreach (var item in items)
        {
            var done = item.Kind == "question"
                ? await rig.AsAsync(ana, s => s.AnswerAsync(item.Id, new InboxAnswerBody { Values = Json("\"A-1009\"") }, Ct))
                : await rig.AsAsync(ana, s => s.DecideAsync(item.Id, new DecisionBody { Decision = "approve" }, Ct, [rig.Pending]));
            done.IsSuccess.Should().BeTrue(item.Kind);
        }

        (await rig.Agents.GetRunAsync(ana, agent, Ct))!.Status.Should().Be("Completed");
        (await rig.Runs.GetAsync(ana, stepInstance, Ct))!.Status.Should().Be("Completed");
        (await rig.Runs.GetAsync(ana, askedInstance, Ct))!.Status.Should().Be("Completed");
        rig.Pending.Items.Should().BeEmpty();
        (await rig.ListAsync(ana)).Value.Items.Should().BeEmpty();

        foreach (var item in items.Where(i => i.Kind != "publication"))
        {
            var again = item.Kind == "question"
                ? await rig.AsAsync(ana, s => s.AnswerAsync(item.Id, new InboxAnswerBody { Values = Json("1") }, Ct))
                : await rig.AsAsync(ana, s => s.DecideAsync(item.Id, new DecisionBody { Decision = "reject" }, Ct));
            again.Error!.Code.Should().Be(StudioErrors.InboxAlreadyDecided, item.Kind);
        }

        (step, asked).Should().NotBe(default);
    }

    [Fact]
    public async Task A_step_two_must_approve_stays_after_the_first_and_resumes_after_the_second()
    {
        var rig = new InboxRig();
        var (_, instance) = await rig.FlowAsync(new FakeWorkflow("claims", "1.0.0") { ApprovalAssignees = ["group:finance"], RequiredApprovers = 2 }, "run_b");
        var dana = Member("user:dana", groups: "finance");
        var ann = Member("user:ann", groups: "finance");
        var (reader, subscription) = rig.Events.Subscribe(Acme);
        using var _ = subscription;

        var item = (await rig.ListAsync(dana)).Value.Items.Single();
        item.RequireApprovers.Should().Be(2);
        (await rig.AsAsync(dana, s => s.DecideAsync(item.Id, new DecisionBody { Decision = "approve" }, Ct))).IsSuccess.Should().BeTrue();
        (await rig.ListAsync(ann)).Value.Items.Should().ContainSingle("one of two has approved");
        reader.TryRead(out var _).Should().BeFalse("the item has not left the inbox");
        (await rig.AsAsync(dana, s => s.DecideAsync(item.Id, new DecisionBody { Decision = "approve" }, Ct))).Error!.Code.Should().Be(StudioErrors.InboxAlreadyDecided);

        (await rig.AsAsync(ann, s => s.DecideAsync(item.Id, new DecisionBody { Decision = "approve" }, Ct))).IsSuccess.Should().BeTrue();
        (await rig.Runs.GetAsync(ann, instance, Ct))!.Status.Should().Be("Completed");
        reader.TryRead(out var removed).Should().BeTrue();
        removed!.Type.Should().Be("inbox.removed");
        (await rig.ListAsync(ann)).Value.Items.Should().BeEmpty();
    }

    [Fact]
    public async Task A_flows_question_is_answered_and_not_decided_and_an_approval_is_decided_and_not_answered()
    {
        var rig = new InboxRig();
        await rig.FlowAsync(new FakeWorkflow("intake", "1.0.0") { Question = "Which order?" }, "run_c");
        await rig.FlowAsync(new FakeWorkflow("claims", "1.0.0") { ApprovalAssignees = ["group:finance"] }, "run_b");
        var ana = Member("user:ana", groups: "finance");
        var items = (await rig.ListAsync(ana)).Value.Items;
        var question = items.Single(i => i.Kind == "question");
        var step = items.Single(i => i.Kind == "stepApproval");
        (await rig.AsAsync(ana, s => s.DecideAsync(question.Id, new DecisionBody { Decision = "approve" }, Ct))).Error!.Fields.Single().Field.Should().Be("id");
        (await rig.AsAsync(ana, s => s.AnswerAsync(step.Id, new InboxAnswerBody { Values = Json("1") }, Ct))).Error!.Fields.Single().Field.Should().Be("id");
        (await rig.AsAsync(Member("user:sam"), s => s.DecideAsync(step.Id, new DecisionBody { Decision = "approve" }, Ct))).Error!.Code.Should().Be(StudioErrors.InboxNotAssigned);
    }
}
