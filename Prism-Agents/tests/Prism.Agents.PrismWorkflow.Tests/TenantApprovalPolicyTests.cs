using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Approvals;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using ApprovalOutcome = Prism.Agents.Hosting.ApprovalOutcome;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.9, <c>TenantApprovalPolicyTests</c> (design 08, section 4.5; HIL-10) on the Prism AI Workflow host, where a tenant's policy for a
/// tool is the policy it stored for the run graph's gate declaration <c>tool:&lt;name&gt;</c>, and the tenant's settings answer for a subject
/// with none: a tenant requires approval where the author did not; it cannot relax a locked rule; each tenant reads its own; a store that cannot
/// be read throws, so that the policy fails closed; and a change does not alter a request already pending.</summary>
[Trait("Category", "Component")]
public sealed class TenantApprovalPolicyTests
{
    private static async Task<string> VersionAsync(AgentRig rig) =>
        (await rig.Process.Services.GetRequiredService<IAgentCatalog>().FindAsync("support", null, Runs.Tenant, Runs.Ct))!.Version;

    private static async Task SetAsync(AgentRig rig, string subject, ApprovalGate gate, string? tenant = null)
    {
        using var scope = TenantScope.Begin(tenant ?? Runs.Tenant.Value);
        await rig.Stores.GatePolicies.SetAsync(tenant ?? Runs.Tenant.Value, AgentRunWorkflow.NameOf("support"), await VersionAsync(rig), subject, gate, Runs.Ct);
    }

    [Fact]
    public async Task A_tenant_requires_approval_in_the_gate_configuration_where_the_author_did_not()
    {
        await using var rig = await AgentRig.StartAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Shipped.")]);
        await SetAsync(rig, "tool:find_order", new ApprovalGate { Mode = ExecutionMode.RequireApproval, Assignees = ["lead"], OnExpiry = ExpiryAction.AutoApprove });

        var handle = await rig.StartRunAsync("Where is order 42?");

        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();
        (request.Approval!.Rule, request.Approval.Approvers.OnExpiry).Should().Be(("tenant:tool:find_order", ApprovalExpiryAction.Reject),
            "a tenant's stored action on expiry is never read: approval on expiry is not a tenant's to set");
        request.Approval.Approvers.Assignees.Should().Equal("lead");
        rig.Find.Calls.Should().BeEmpty();
        await rig.Control.DecideAsync(Callers.Of("lead"), handle.Id, request.RequestId, ApprovalOutcome.Approve("lead"), Runs.Ct);
        (await rig.ResultAsync(handle)).Status.Should().Be(RunStatus.Completed);
        rig.Find.Calls.Should().ContainSingle();
    }

    [Fact]
    public async Task A_tenant_cannot_relax_a_locked_rule()
    {
        await using var rig = await AgentRig.StartAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("lead").Locked()));
        await SetAsync(rig, "tool:refund_order", new ApprovalGate { Mode = ExecutionMode.Autonomous });

        var handle = await rig.StartRunAsync();

        (await rig.ParkedAsync(handle.Id)).Pending.Single().Approval!.Rule.Should().Be("agent:0", "the author's locked rule stands");
    }

    [Fact]
    public async Task Each_tenant_reads_its_own_policy_and_the_settings_answer_for_a_subject_with_none()
    {
        await using var rig = await AgentRig.StartAsync([ScriptedSteps.Answer("unused")]);
        await SetAsync(rig, "tool:find_order", new ApprovalGate { Mode = ExecutionMode.RequireApproval, Assignees = ["acme-lead"], RequiredApprovers = 2 }, "acme");
        var overrides = rig.Process.Services.GetRequiredService<IApprovalPolicyOverrides>();
        var version = await VersionAsync(rig);

        var acme = (await overrides.GetAsync(new TenantId("acme"), "support", version, Runs.Ct)).Should().ContainSingle().Subject;
        (acme.Subject, acme.Mode, acme.RequiredApprovers).Should().Be(("tool:find_order", ApprovalOverrideMode.RequireApproval, 2));
        (await overrides.GetAsync(Runs.Tenant, "support", version, Runs.Ct)).Should().BeEmpty("another tenant's policy is not this one's");
        overrides.Should().BeOfType<GatePolicyOverrides>();
    }

    [Fact]
    public async Task A_gate_store_that_cannot_be_read_fails_the_read_so_that_the_policy_fails_closed()
    {
        var overrides = new GatePolicyOverrides(new ServiceCollection().AddSingleton<IGatePolicyStore>(new UnreadableGateStore()).BuildServiceProvider(), null);

        var read = async () => await overrides.GetAsync(Runs.Tenant, "support", "1", Runs.Ct);

        await read.Should().ThrowAsync<TimeoutException>();
    }

    [Fact]
    public async Task A_change_does_not_alter_a_pending_request()
    {
        await using var rig = await AgentRig.StartAsync([ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("lead")));
        var handle = await rig.StartRunAsync();
        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();

        await SetAsync(rig, "tool:refund_order", new ApprovalGate { Mode = ExecutionMode.RequireApproval, Assignees = ["boss"] });

        (await rig.StateAsync(handle.Id, _ => true)).Pending.Single().Approval!.Approvers.Assignees.Should().Equal("lead");
        await rig.Control.DecideAsync(Callers.Of("lead"), handle.Id, request.RequestId, ApprovalOutcome.Approve("lead"), Runs.Ct);
        (await rig.ResultAsync(handle)).Status.Should().Be(RunStatus.Completed);
    }

    private sealed class UnreadableGateStore : IGatePolicyStore
    {
        public ValueTask<ApprovalGate?> FindAsync(string? tenantId, string workflowName, string workflowVersion, string executorId, string? instanceId, CancellationToken cancellationToken) =>
            throw new TimeoutException();

        public ValueTask<IReadOnlyDictionary<string, ApprovalGate>> ListAsync(string? tenantId, string workflowName, string workflowVersion, CancellationToken cancellationToken) =>
            throw new TimeoutException();

        public ValueTask SetAsync(string? tenantId, string workflowName, string workflowVersion, string executorId, ApprovalGate gate, CancellationToken cancellationToken) =>
            throw new TimeoutException();

        public ValueTask<bool> RemoveAsync(string? tenantId, string workflowName, string workflowVersion, string executorId, CancellationToken cancellationToken) =>
            throw new TimeoutException();

        public ValueTask SetInstanceOverrideAsync(string instanceId, string executorId, ApprovalGate gate, CancellationToken cancellationToken) => throw new TimeoutException();
    }
}
