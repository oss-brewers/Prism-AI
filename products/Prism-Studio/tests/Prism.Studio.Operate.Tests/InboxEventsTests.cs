using System.Text.Json;
using Prism.Studio.Apps;
using Prism.Studio.Operate.Inbox;
using Prism.Studio.Testing;
using static Prism.Studio.Operate.Tests.InboxRig;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.2: an item appears in an open stream within a second of its run parking, and leaves it when another person decides.</summary>
public sealed class InboxEventsTests
{
    [Fact]
    public async Task An_item_appears_in_an_open_stream_when_its_run_parks_and_leaves_when_another_person_decides()
    {
        var rig = new InboxRig();
        var (reader, subscription) = rig.Events.Subscribe(Acme);
        using var _ = subscription;
        var (other, otherSubscription) = rig.Events.Subscribe(new WorkspaceId("globex"));
        using var __ = otherSubscription;

        // The follower of the run sees it park and tells the inbox, as RunTurnWriter does on approval.requested.
        var (run, _) = await rig.FlowAsync(new FakeWorkflow("claims", "1.0.0") { ApprovalAssignees = ["group:finance"] }, "run_b");
        var item = (await rig.ListAsync(Member("user:dana", groups: "finance"))).Value.Items.Single();
        await rig.Signals.AddedAsync(new InboxArrival(Acme, item.Id, item.Kind, run) { Assignees = ["group:finance"] }, Ct);

        using var second = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var added = await reader.ReadAsync(second.Token);
        added.Type.Should().Be("inbox.added");
        JsonSerializer.SerializeToElement(added.Data).GetProperty("id").GetString().Should().Be(item.Id);
        other.TryRead(out var _).Should().BeFalse("another workspace's stream hears nothing");

        (await rig.AsAsync(Member("user:ann", groups: "finance"), s => s.DecideAsync(item.Id, new DecisionBody { Decision = "approve" }, Ct))).IsSuccess.Should().BeTrue();
        using var again = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var removed = await reader.ReadAsync(again.Token);
        removed.Type.Should().Be("inbox.removed");
        JsonSerializer.SerializeToElement(removed.Data).GetProperty("id").GetString().Should().Be(item.Id);
    }

    [Fact]
    public async Task A_run_that_ends_takes_its_items_out_and_a_closed_stream_hears_nothing_more()
    {
        var rig = new InboxRig();
        var (reader, subscription) = rig.Events.Subscribe(Acme);
        await rig.Signals.RemovedAsync(Acme, new RunId("run_x"), null, Ct);
        var removed = await reader.ReadAsync(Ct);
        JsonSerializer.SerializeToElement(removed.Data).GetProperty("runId").GetString().Should().Be("run_x");

        subscription.Dispose();
        rig.Events.Publish(Acme, new InboxEvent("inbox.added", new { id = "x" }));
        reader.Completion.IsCompleted.Should().BeTrue();
    }
}
