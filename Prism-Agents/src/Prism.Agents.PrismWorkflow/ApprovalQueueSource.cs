using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Approvals;
using Prism.Agents.Tenancy;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace Prism.Agents.PrismWorkflow;

/// <summary>The queue of approvals on Prism AI Workflow (design 08, section 4.2; HIL-9; WP-4.7): the tenant's pending approvals that a run's
/// turn raised, read from Prism AI Workflow's approval store, the same store that lists the approvals of a workflow's own gates. Each is shown
/// from its view (<see cref="ApprovalRequestView"/>), which holds no argument; the core's queue applies the approver rules for the caller.</summary>
internal sealed class ApprovalQueueSource(IServiceProvider services) : IApprovalQueueSource
{
    public async ValueTask<IReadOnlyList<ApprovalQueueItem>> ListPendingAsync(TenantId tenant, int limit, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        var store = services.GetRequiredService<IApprovalStore>();
        using var scope = TenantScope.Begin(tenant.Value);
        var items = new List<ApprovalQueueItem>();
        foreach (var approval in (await store.QueryPendingAsync(tenant.Value, null, limit, ct)).OrderBy(a => a.CreatedAt))
        {
            if (approval is not { State: ApprovalState.Pending, RaisedByNode: true } || !string.Equals(approval.TenantId, tenant.Value, StringComparison.Ordinal)
                || PrismWorkflowRunHost.ViewOf(approval) is not { } view || !RunId.TryParse(view.Run, out var run))
            {
                continue;
            }

            var votes = (await store.GetDecisionsAsync(approval.ApprovalId, ct)).Count(d => d.Outcome != ApprovalOutcomeKind.Reject);
            items.Add(new ApprovalQueueItem
            {
                RequestId = view.RequestId,
                Tenant = tenant,
                Run = run,
                Agent = view.Agent,
                AgentVersion = view.AgentVersion,
                Step = view.Step,
                CallId = view.CallId,
                Tool = view.Tool,
                Subject = approval.ExecutorId,
                Rule = view.Rule,
                Reason = approval.Reason ?? view.Reason,
                RequestedFor = view.RequestedFor,
                Assignees = approval.Assignees,
                RequiredApprovers = approval.RequiredApprovers,
                Approvals = votes,
                Escalated = approval.EscalatedOnce,
                SeparateFromRequester = approval.RequireSegregationOfDuties,
                AllowEdit = approval.AllowModification,
                RaisedAt = approval.CreatedAt,
                ExpiresAt = approval.ExpiresAt,
                ArgumentsSha256 = view.ArgumentsSha256,
            });
        }

        return items;
    }
}
