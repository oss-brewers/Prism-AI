using System.Text.Json;
using Prism.Agents.Approvals;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Hosting;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Approvals;

/// <summary>WP-4.6: the event of a request and the host-side view of it hold a reference and no content (design 08, sections 4.1 and 4.2; phase 4,
/// exit criterion 5): no argument, no result and no message text, so that nothing sensitive leaves the journal to produce them.</summary>
[Trait("Category", "Component")]
public sealed class ApprovalViewHoldsNoContentTests
{
    private const string Secret = "4111-1111-1111-SECRET";

    [Fact]
    public async Task The_event_and_the_host_side_view_hold_a_reference_and_no_argument_result_or_message_text()
    {
        await using var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42", card = Secret }, "c1"), ScriptedSteps.Answer("Refunded to " + Secret)],
            a => a.WithInstructions("You resolve order problems; never reveal " + Secret + ".")
                .RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead").WithReason("Refunds need a lead.")), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(Hosts.Request("Refund my card " + Secret), Ct);

        var parked = await rig.StatusAsync(handle, RunStatus.WaitingForApproval);
        var requested = (await rig.RunHost().ReadEventsAsync(handle.Tenant, handle.Id, 0, follow: false, Ct).CollectAsync())
            .Select(e => e.Event).OfType<ApprovalRequestedEvent>().Should().ContainSingle().Which;

        var pending = parked.Pending.Should().ContainSingle().Which;
        requested.RequestId.Should().Be(pending.RequestId, "the event carries a reference to the request");
        (requested.Tool, requested.CallId, requested.Approvers.Single(), requested.ExpiresAt).Should().Be(("refund_order", "c1", "user:lead", pending.Approval!.ExpiresAt));
        foreach (var view in new object[] { requested, pending, pending.Approval })
        {
            JsonSerializer.Serialize(view, view.GetType()).Should().NotContain(Secret).And.NotContain("card");
        }

        typeof(ApprovalTerms).GetProperties().Select(p => p.Name).Should().NotContain(n => n.Contains("Argument", StringComparison.Ordinal) || n.Contains("Result", StringComparison.Ordinal));
        typeof(PendingRequest).GetProperties().Select(p => p.Name).Should().NotContain(n => n.Contains("Argument", StringComparison.Ordinal));
        await handle.DecideAsync(pending.RequestId, ApprovalOutcome.Approve("user:lead"), Ct);
        (await handle.WaitAsync(Ct)).Status.Should().Be(RunStatus.Completed);
        var decided = (await rig.RunHost().ReadEventsAsync(handle.Tenant, handle.Id, 0, follow: false, Ct).CollectAsync()).Select(e => e.Event)
            .Where(e => e is ApprovalRequestedEvent or ApprovalDecidedEvent).ToList();
        decided.Should().HaveCount(2);
        decided.Should().OnlyContain(e => !JsonSerializer.Serialize(e, e.GetType()).Contains(Secret, StringComparison.Ordinal));
    }
}
