using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.Audit;
using Prism.Agents.Hosting;
using Prism.Agents.Lifecycle;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway.Testing;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using ApprovalOutcome = Prism.Agents.Hosting.ApprovalOutcome;
using RunStatus = Prism.Agents.Runs.RunStatus;
using TenantScope = Prism.Workflows.Abstractions.TenantScope;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.12, the cases of WP-3.10's <c>DeletionCompletenessTests</c> that waited for <c>PW-ERASE</c>, on the Prism AI Workflow host
/// (design 02, sections 5 and 10; MEM-6, TEN-8, FLW-6): a tenant's deletion reaches the durable host through <c>IRunHost.EraseTenantAsync</c>,
/// and the deletion of a run through <c>IRunHost.EraseAsync</c>; afterwards no instance, checkpoint, approval, request or event of the tenant or
/// of the run remains in Prism AI Workflow's stores, and a run of another tenant is untouched. On Prism AI Workflow's in-memory stores; the
/// scan of the tables of <c>prism_workflow</c> is the PostgreSQL half, in <c>Prism.Agents.IntegrationTests</c>.</summary>
[Trait("Category", "Security")]
public sealed class DeletionCompletenessTests
{
    private static readonly System.Security.Claims.ClaimsPrincipal Admin = Callers.Of("admin",
        [Permissions.DataDelete, Permissions.TenantsManage, Permissions.ApprovalsDecide, Permissions.RunsAnswer, Permissions.RunsReadContent]);

    private static ScriptedResponse[] Script =>
    [
        ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"), ScriptedSteps.Answer("Refunded."),
        ScriptedSteps.ToolCall(RuntimeTools.AskUserName, new { question = "Which order?", answer_schema = new { type = "string" } }, "q1"), ScriptedSteps.Answer("Thanks."),
    ];

    [Fact]
    public async Task A_deleted_tenant_leaves_no_instance_checkpoint_approval_request_or_event_in_Prism_AI_Workflows_stores()
    {
        await using var rig = await AgentRig.StartAsync(Script, a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead")),
            o =>
            {
                o.Agents += a => a.Tenancy.DeletionGrace = TimeSpan.Zero;
                o.Services += s => s.Replace(ServiceDescriptor.Singleton<IAuditWriter>(sp => new StoreAuditWriter(sp.GetRequiredService<Storage.IAuditStore>())));
            });
        var instances = await TwoEndedRunsAsync(rig);
        foreach (var instance in instances)
        {
            (await HeldAsync(rig, instance)).Should().BePositive("the run left records in every store before the deletion");
        }

        await rig.Process.Services.GetRequiredService<ITenantAdministration>().RequestDeletionAsync(Admin, Runs.Tenant, Runs.Ct);
        (await RetentionService.Create(rig.Process.Services).RunOnceAsync(Runs.Ct)).DeletionsCompleted.Should().Be(1);

        foreach (var instance in instances)
        {
            (await HeldAsync(rig, instance)).Should().Be(0, $"nothing of the instance {instance} remains");
        }

        using (TenantScope.BeginSystem("test: scan"))
        {
            (await rig.Stores.Instances.QueryAsync(new InstanceQuery { TenantId = Runs.Tenant.Value, Limit = 100 }, Runs.Ct)).Items.Should().BeEmpty();
            (await rig.Stores.Approvals.QueryPendingAsync(Runs.Tenant.Value, null, 100, Runs.Ct)).Should().BeEmpty();
        }

        (await rig.Host.GetStateAsync(Runs.Tenant, new RunId("absent-run"), Runs.Ct)).Should().BeNull();
    }

    [Fact]
    public async Task A_deleted_run_leaves_nothing_of_its_instance_and_the_tenants_other_runs_stay()
    {
        await using var rig = await AgentRig.StartAsync(Script, a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead")));
        var instances = await TwoEndedRunsAsync(rig);
        var runs = (await rig.Process.Services.GetRequiredService<IRunStore>().ListAsync(Runs.Tenant, new RunQuery(), Runs.Ct)).Items.OrderBy(r => r.CreatedAt).ToList();

        await rig.Process.Services.GetRequiredService<ITenantAdministration>().DeleteRunAsync(Admin, Runs.Tenant, runs[0].Id, Runs.Ct);

        (await HeldAsync(rig, instances[0])).Should().Be(0, "the deleted run's instance, events, checkpoints and approval are erased");
        (await HeldAsync(rig, instances[1])).Should().BePositive("the other run is untouched");
        (await rig.Host.GetStateAsync(Runs.Tenant, runs[0].Id, Runs.Ct)).Should().BeNull();
        (await rig.Host.GetStateAsync(Runs.Tenant, runs[1].Id, Runs.Ct))!.Status.Should().Be(RunStatus.Completed);
    }

    // A run decided by an approver, then one answered by its user: between them they leave an instance, events, checkpoints, an approval with
    // its decision and a request of the port input.
    private static async Task<IReadOnlyList<string>> TwoEndedRunsAsync(AgentRig rig)
    {
        var approved = await rig.StartRunAsync();
        var approval = (await rig.ParkedAsync(approved.Id)).Pending.Single();
        await rig.Control.DecideAsync(Callers.Of("lead"), approved.Id, approval.RequestId, ApprovalOutcome.Approve("lead"), Runs.Ct);
        (await rig.ResultAsync(approved)).Status.Should().Be(RunStatus.Completed);

        var asked = await rig.StartRunAsync("Refund my order.");
        var question = (await rig.ParkedAsync(asked.Id, RunStatus.WaitingForInput)).Pending.Single();
        await rig.Control.AnswerAsync(Callers.Of("cust-1", []), asked.Id, question.RequestId, JsonElement.Parse("\"42\""), Runs.Ct);
        (await rig.ResultAsync(asked)).Status.Should().Be(RunStatus.Completed);

        return [(await Runs.InstanceAsync(rig.Stores, approved.Id)).InstanceId, (await Runs.InstanceAsync(rig.Stores, asked.Id)).InstanceId];
    }

    // How many records of the instance Prism AI Workflow's stores hold: the instance, its events, checkpoints, approvals and requests.
    private static async Task<int> HeldAsync(AgentRig rig, string instance)
    {
        using var scope = TenantScope.BeginSystem("test: scan");
        var held = await rig.Stores.Instances.GetAsync(instance, Runs.Ct) is null ? 0 : 1;
        await foreach (var _ in rig.Stores.Events.ReadAsync(instance, 0, Runs.Ct))
        {
            held++;
        }

        held += (await rig.Stores.Checkpoints.RetrieveIndexAsync(instance)).Count();
        held += (await rig.Stores.Approvals.ListForInstanceAsync(instance, Runs.Ct)).Count;
        held += (await rig.Stores.Requests.ListForInstanceAsync(instance, Runs.Ct)).Count;
        return held;
    }

    // The audit trail of the run's stores: a tenant's deletion reads back the records it writes, which the rig's recording writer does not keep.
    private sealed class StoreAuditWriter(Storage.IAuditStore store) : IAuditWriter
    {
        public ValueTask<AuditRecord> WriteAsync(TenantId tenant, AuditRecordDraft record, CancellationToken ct) => store.AppendAsync(tenant, record, ct);
    }
}
