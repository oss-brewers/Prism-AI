using Prism.Studio.Kernel;
using Prism.Studio.Operate.Inbox;
using Prism.Studio.Publishing;
using Prism.Studio.Testing;
using static Prism.Studio.Operate.Tests.InboxRig;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.2: the inbox is one list from three queues, in one order, and paging across them is stable.</summary>
public sealed class InboxMergeTests
{
    [Fact]
    public async Task Items_of_the_three_queues_are_in_one_order_with_their_runs_app_and_design()
    {
        var rig = new InboxRig();
        var agent = await rig.AgentAsync(new FakeAgent("refunds", "v1") { ApprovalAssignees = [] }, "run_a");
        var (flow, _) = await rig.FlowAsync(new FakeWorkflow("claims", "1.0.0") { ApprovalAssignees = ["group:finance"], RequiredApprovers = 2 }, "run_b");
        rig.Pending.Items.Add(new PendingChange(Guid.NewGuid(), "publication", "support", "intake", "user:sam", rig.Time.GetUtcNow()) { CanDecide = true });
        rig.Time.Advance(TimeSpan.FromSeconds(1));
        var (asked, _) = await rig.FlowAsync(new FakeWorkflow("intake", "1.0.0") { Question = "Which order?" }, "run_c");

        var items = (await rig.ListAsync(Member("user:ana", groups: "finance"))).Value.Items;
        items.Select(i => i.Id[..3]).Should().Equal("ag:", "wf:", "st:", "wf:");
        items.Select(i => i.Kind).Should().Equal("toolApproval", "stepApproval", "publication", "question");
        items.Should().BeInAscendingOrder(i => i.RaisedAt);

        var step = items[1];
        (step.RunId, step.App, step.Design, step.RequireApprovers).Should().Be((flow.Value, "claims", "claims", 2));
        step.Others.Should().Equal("group:finance");
        items[0].RunId.Should().Be(agent.Value);
        items[3].RunId.Should().Be(asked.Value);
        items[3].Title.Should().Be("Which order?");
        items[3].CanDecide.Should().BeTrue("a question that names no one is for every member who may answer");
    }

    [Fact]
    public async Task Paging_follows_the_last_item_of_the_page_before_whatever_arrives_meanwhile()
    {
        var rig = new InboxRig();
        for (var i = 0; i < 5; i++)
        {
            await rig.AgentAsync(new FakeAgent($"agent-{i}", "v1") { ApprovalAssignees = [] }, $"run_{i}");
        }

        var ana = Member("user:ana");
        var first = (await rig.ListAsync(ana, limit: 2)).Value;
        first.Items.Should().HaveCount(2);
        first.NextCursor.Should().NotBeNull();

        // An item raised after the first page, in another queue, comes at the end; none is skipped or repeated.
        await rig.FlowAsync(new FakeWorkflow("late", "1.0.0") { ApprovalAssignees = [] }, "run_late");
        var seen = first.Items.Select(i => i.Id).ToList();
        var cursor = first.NextCursor;
        while (cursor is not null)
        {
            var page = (await rig.ListAsync(ana, limit: 2, cursor: cursor)).Value;
            seen.AddRange(page.Items.Select(i => i.Id));
            cursor = page.NextCursor;
        }

        seen.Should().HaveCount(6).And.OnlyHaveUniqueItems();
        seen[^1].Should().StartWith("wf:");
        (await rig.ListAsync(ana, cursor: "not a cursor")).Error!.Fields.Single().Field.Should().Be("cursor");
    }

    [Fact]
    public void A_cursor_round_trips_and_rejects_what_is_not_one()
    {
        var at = new DateTimeOffset(2026, 12, 28, 9, 0, 0, TimeSpan.Zero);
        InboxCursor.TryRead(InboxCursor.After(at, "ag:abc"), out var read, out var id).Should().BeTrue();
        (read, id).Should().Be((at, "ag:abc"));
        foreach (var bad in new[] { null, "", "!!", Convert.ToBase64String("x\ny"u8.ToArray()), Convert.ToBase64String("12\n"u8.ToArray()), new string('A', 2000) })
        {
            InboxCursor.TryRead(bad, out _, out _).Should().BeFalse();
        }

        InboxCursor.IsAfter(at, "b", at, "a").Should().BeTrue();
        InboxCursor.IsAfter(at, "a", at, "a").Should().BeFalse();
        InboxCursor.IsAfter(at.AddTicks(-1), "z", at, "a").Should().BeFalse();
    }
}
