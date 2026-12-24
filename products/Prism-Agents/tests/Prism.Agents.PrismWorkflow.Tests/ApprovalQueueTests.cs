using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Approvals;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.7, <c>ApprovalQueueTests</c> (design 08, section 4.2; HIL-9): the approvals that wait are listed from Prism AI Workflow's
/// approval store for the caller's tenant, with no argument; one leaves the list when it is decided; another tenant's are never listed; and the
/// list leaves out what the caller may not decide.</summary>
[Trait("Category", "Component")]
public sealed class ApprovalQueueTests
{
    private static Task<AgentRig> RigAsync(Action<Definition.ApprovalRuleBuilder> rule) =>
        AgentRig.StartAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => rule(r.ForTool("refund_order"))));

    [Fact]
    public async Task A_pending_approval_is_listed_for_its_tenant_and_leaves_the_list_when_decided()
    {
        await using var rig = await RigAsync(r => r.AssignTo("user:lead").WithReason("Refunds need a lead."));
        var handle = await rig.StartRunAsync();
        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();
        var queue = rig.Process.Services.GetRequiredService<IApprovalQueue>();

        var item = (await queue.ListAsync(Callers.Of("lead"), 10, Runs.Ct)).Should().ContainSingle().Subject;

        (item.RequestId, item.Run, item.Tenant, item.Agent, item.Tool, item.Subject, item.Reason, item.RequestedFor).Should()
            .Be((request.RequestId, handle.Id, Runs.Tenant, "support", "refund_order", "tool:refund_order", "Refunds need a lead.", "cust-1"));
        item.ArgumentsSha256.Should().Be((await rig.CallAsync(handle.Id, "c1")).ArgumentsSha256, "the queue shows the arguments by their hash, never the arguments");
        item.Assignees.Should().Equal("lead");
        (item.RequiredApprovers, item.Approvals).Should().Be((1, 0));

        await rig.Control.DecideAsync(Callers.Of("lead"), handle.Id, request.RequestId, ApprovalOutcome.Approve("lead"), Runs.Ct);
        (await queue.ListAsync(Callers.Of("lead"), 10, Runs.Ct)).Should().BeEmpty("a decided approval leaves the queue");
        (await rig.ResultAsync(handle)).Status.Should().Be(RunStatus.Completed);
    }

    [Fact]
    public async Task Another_tenants_approvals_are_never_listed()
    {
        await using var rig = await RigAsync(r => r.AssignTo("user:lead"));
        var handle = await rig.StartRunAsync();
        await rig.ParkedAsync(handle.Id);
        var source = rig.Process.Services.GetRequiredService<IApprovalQueueSource>();

        (await source.ListPendingAsync(Runs.Tenant, 10, Runs.Ct)).Should().ContainSingle();
        (await source.ListPendingAsync(new TenantId("tenant-other"), 10, Runs.Ct)).Should().BeEmpty("a tenant sees its own approvals only");
    }

    [Fact]
    public async Task The_list_leaves_out_what_the_caller_may_not_decide()
    {
        await using var rig = await RigAsync(r => r.AssignTo("cust-1", "group:leads").SeparateFromRequester());
        var handle = await rig.StartRunAsync();
        await rig.ParkedAsync(handle.Id);
        var queue = rig.Process.Services.GetRequiredService<IApprovalQueue>();

        (await queue.ListAsync(Callers.Of("bob"), 10, Runs.Ct)).Should().BeEmpty("bob is no approver");
        (await queue.ListAsync(Callers.Of("cust-1"), 10, Runs.Ct)).Should().BeEmpty("the user the run acts for may not decide where duties are separated");
        (await queue.ListAsync(Callers.Of("sam", null, "leads"), 10, Runs.Ct)).Should().ContainSingle("a holder of an assignee group may decide");
        var refused = async () => await queue.ListAsync(Callers.Of("sam", [Permissions.RunsRead], "leads"), 10, Runs.Ct);
        await refused.Should().ThrowAsync<PermissionDeniedException>("the queue needs approvals.decide");
    }

    [Fact]
    public async Task A_host_that_keeps_no_queue_offers_none()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents();
        await using var provider = services.BuildServiceProvider();

        var list = async () => await provider.GetRequiredService<IApprovalQueue>().ListAsync(Callers.Of("lead"), 10, Runs.Ct);

        await list.Should().ThrowAsync<CapabilityNotSupportedException>();
    }
}
