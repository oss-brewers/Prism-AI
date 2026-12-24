using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Approvals;
using Prism.Agents.Hosting;
using Prism.Agents.Security;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Management;
using Prism.Agents.Tests.Runtime;
using Prism.Agents.Tests.ToolCalls;
using Prism.Agents.Tools;
using static Prism.Agents.Tests.Management.Callers;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Approvals;

/// <summary>WP-4.6: what an approver is shown (design 08, section 4.1; HIL-6). The request holds every field of the design, is built from the
/// journal so that it is the same after a restart, and reaches a caller without the content permission without its arguments.</summary>
[Trait("Category", "Component")]
public sealed class ApprovalRequestSpecTests
{
    private static async Task<(Rig Rig, RunCursor Cursor, DateTimeOffset ScreenedAt)> WaitingAsync()
    {
        var rig = await RigAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42", amount = 250 }, "c1"), ScriptedSteps.Answer("Refunded.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("group:support-leads", "user:lead").RequireApprovers(2).ExpiresAfter(TimeSpan.FromHours(4))
                .OnExpiry(ApprovalExpiryAction.EndRun).EscalateTo("user:boss").AllowEdit().SeparateFromRequester().WithReason("Refunds above 100 need two leads.")),
            h => h.Authorizing());
        var cursor = await rig.StartAsync(new RunPrincipal(new UserId("cust-1")));
        var screenedAt = rig.Host.Time.GetUtcNow();
        (await rig.RunAsync(cursor)).Single().Should().BeOfType<StepOutcome.Wait>();
        return (rig, cursor, screenedAt);
    }

    [Fact]
    public async Task The_spec_holds_every_field_of_the_design()
    {
        var (rig, cursor, screenedAt) = await WaitingAsync();
        await using var owned = rig;
        var record = await rig.RecordAsync(cursor);
        var call = (await rig.StepAsync(cursor, 0))!.Calls.Single();

        var spec = await rig.Host.Control().GetApprovalRequestAsync(Operator, cursor.Run, $"{cursor.Run}/0/c1", Ct);

        spec.Should().Be(new ApprovalRequestSpec
        {
            RequestId = $"{cursor.Run}/0/c1",
            Subject = "tool:refund_order",
            Tenant = cursor.Tenant,
            Agent = "support",
            AgentVersion = record.AgentVersion,
            Run = cursor.Run,
            Step = 0,
            CallId = "c1",
            Tool = "refund_order",
            Arguments = JsonElement.Parse("""{"number":"42","amount":250}"""),
            ArgumentsSha256 = call.ArgumentsSha256,
            Risk = ToolRisk.StateChanging,
            RequestedFor = "cust-1",
            ExpiresAt = screenedAt + TimeSpan.FromHours(4),
            Approvers = new ApproverRules
            {
                Assignees = ["group:support-leads", "user:lead"],
                RequiredApprovers = 2,
                ExpiresAfter = TimeSpan.FromHours(4),
                OnExpiry = ApprovalExpiryAction.EndRun,
                EscalationAssignees = ["user:boss"],
                AllowEdit = true,
                SeparateFromRequester = true,
            },
            Rule = "agent:0",
            Reason = "Refunds above 100 need two leads.",
        });
        spec!.OnExpiry.Should().Be(ApprovalExpiryAction.EndRun);
        (await rig.Host.Control().GetApprovalRequestAsync(Operator, cursor.Run, $"{cursor.Run}/0/nope", Ct)).Should().BeNull();
        (await rig.Host.Control().GetApprovalRequestAsync(Operator, cursor.Run, "another-run/0/c1", Ct)).Should().BeNull();
        ApprovalRequests.Parse(cursor.Run, $"{cursor.Run}/x/c1").Should().BeNull();
        ApprovalRequests.Parse(cursor.Run, $"{cursor.Run}/3/").Should().BeNull();
        ApprovalRequests.Parse(cursor.Run, $"{cursor.Run}/3/c/d").Should().Be((3, "c/d"));
    }

    [Fact]
    public async Task It_is_the_same_after_a_restart()
    {
        var (rig, cursor, _) = await WaitingAsync();
        await using var owned = rig;
        var before = await rig.Host.Control().GetApprovalRequestAsync(Operator, cursor.Run, $"{cursor.Run}/0/c1", Ct);

        // A later process: the clock has moved on, the step is entered again by a new stepper, and the request is read by new services over the
        // same stores. Nothing of the request was held but the journal.
        rig.Host.Time.Advance(TimeSpan.FromHours(1));
        var again = (await rig.RunAsync(cursor)).Single().Should().BeOfType<StepOutcome.Wait>().Which;
        var control = ActivatorUtilities.CreateInstance<Prism.Agents.Management.RunControl>(rig.Host.Services, Prism.Agents.Management.CallerAccess.Of(rig.Host.Services));
        var after = await control.GetApprovalRequestAsync(Operator, cursor.Run, $"{cursor.Run}/0/c1", Ct);

        after.Should().Be(before);
        again.Requests.Single().Approval!.ExpiresAt.Should().Be(before!.ExpiresAt, "the expiry is the one screening wrote, not one from the restart");
    }

    [Fact]
    public async Task A_caller_without_the_content_permission_receives_it_without_arguments()
    {
        var (rig, cursor, _) = await WaitingAsync();
        await using var owned = rig;
        var full = await rig.Host.Control().GetApprovalRequestAsync(Operator, cursor.Run, $"{cursor.Run}/0/c1", Ct);

        var withheld = await rig.Host.Control().GetApprovalRequestAsync(With(Permissions.ApprovalsDecide), cursor.Run, $"{cursor.Run}/0/c1", Ct);

        withheld!.ArgumentsWithheld.Should().BeTrue();
        withheld.Arguments.ValueKind.Should().Be(JsonValueKind.Null);
        withheld.Should().Be(full! with { Arguments = withheld.Arguments, ArgumentsWithheld = true }, "everything but the arguments is shown");
        var refused = async () => await rig.Host.Control().GetApprovalRequestAsync(With(Permissions.RunsReadContent), cursor.Run, $"{cursor.Run}/0/c1", Ct);
        await refused.Should().ThrowAsync<PermissionDeniedException>();
    }
}
