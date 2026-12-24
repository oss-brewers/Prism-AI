using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Audit;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Workflows.Core;
using WorkflowAuditStore = Prism.Workflows.Core.IAuditStore;

namespace Prism.Agents.PrismWorkflow;

/// <summary>Prism AI Workflow's audit store, routed into the one audit trail (design 08, section 3.1; design 09, section 8): a decision on an
/// approval, a refused decision, an escalation (WP-4.8) and an erasure are written through <see cref="IAuditWriter"/> as the suite's actions, with the run the instance
/// stands for; every record is also kept by the store Prism AI Workflow had, which its own reads use. The instance's control actions are not
/// written again: <c>IRunControl</c> audits the operation a caller asked for. It never throws, since an audit write sits on Prism AI Workflow's
/// decision path (finding N7): a record it cannot write is retried, then logged.</summary>
internal sealed class SuiteAuditStore(WorkflowAuditStore inner, IServiceProvider services, ILogger<SuiteAuditStore>? logger = null) : WorkflowAuditStore
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    public async ValueTask WriteAsync(AuditEntry entry, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(entry);
        try
        {
            await inner.WriteAsync(entry, cancellationToken);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogWarning(e, "Prism AI Workflow's own audit store did not keep {Action}.", entry.Action);
        }

        if (Map(entry) is not { } mapped || entry.TenantId is not { Length: > 0 } tenant)
        {
            return;
        }

        for (var attempt = 1; attempt <= 3; attempt++)
        {
            try
            {
                var run = await RunOfAsync(entry.InstanceId, cancellationToken);
                await services.GetRequiredService<IAuditWriter>().WriteAsync(new TenantId(tenant), new AuditRecordDraft
                {
                    ActorKind = string.IsNullOrWhiteSpace(entry.ActorId) || entry.ActorId.StartsWith("system", StringComparison.Ordinal) ? AuditActorKinds.System : AuditActorKinds.User,
                    ActorId = string.IsNullOrWhiteSpace(entry.ActorId) ? "system" : entry.ActorId,
                    Action = mapped.Action,
                    TargetKind = mapped.TargetKind,
                    TargetId = entry.ApprovalId ?? entry.InstanceId ?? tenant,
                    Outcome = mapped.Outcome,
                    Run = run,
                    Details = new Dictionary<string, string>(StringComparer.Ordinal) { ["source"] = "prism-workflow", ["action"] = entry.Action },
                    At = entry.OccurredAt,
                }, cancellationToken);
                return;
            }
            catch (Exception e) when (e is not OperationCanceledException && attempt < 3)
            {
                _logger.LogDebug(e, "The audit record {Action} was not written on attempt {Attempt}.", mapped.Action, attempt);
                await Task.Delay(TimeSpan.FromMilliseconds(50 * attempt), cancellationToken);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                _logger.LogError(e, "The audit record {Action} of Prism AI Workflow's {Source} could not be written to the audit trail.", mapped.Action, entry.Action);
            }
        }
    }

    public ValueTask<IReadOnlyList<AuditEntry>> QueryAsync(string? instanceId, int limit, CancellationToken cancellationToken) => inner.QueryAsync(instanceId, limit, cancellationToken);

    public ValueTask<int> PurgeAsync(DateTimeOffset olderThan, int max, CancellationToken cancellationToken) => inner.PurgeAsync(olderThan, max, cancellationToken);

    // The suite's trail keeps its records under its own retention (design 09, section 8): a tenant's erasure removes Prism AI Workflow's copy.
    public ValueTask<int> DeleteForTenantAsync(string tenantId, CancellationToken cancellationToken) => inner.DeleteForTenantAsync(tenantId, cancellationToken);

    /// <summary>The suite's action of one of Prism AI Workflow's, or null for one the suite audits itself or does not keep.</summary>
    internal static (string Action, string TargetKind, string Outcome)? Map(AuditEntry entry) => entry.Action switch
    {
        "approval.approve" or "approval.approvewithmodification" => (AuditActions.ApprovalDecision, "approval", AuditOutcomes.Succeeded),
        "approval.reject" => (AuditActions.ApprovalDecision, "approval", AuditOutcomes.Denied),
        "approval.refused" => (AuditActions.ApprovalDecisionRefused, "approval", AuditOutcomes.Denied),
        "approval.escalated" => (AuditActions.ApprovalEscalated, "approval", AuditOutcomes.Succeeded),
        "instance.erased" => (AuditActions.DataDelete, "run", AuditOutcomes.Succeeded),
        "tenant.erased" => (AuditActions.DataDelete, "tenant", AuditOutcomes.Succeeded),
        _ => null,
    };

    private async ValueTask<RunId?> RunOfAsync(string? instanceId, CancellationToken ct)
    {
        if (instanceId is null || await services.GetRequiredService<IInstanceStore>().GetAsync(instanceId, ct) is not { CorrelationId: { } correlation })
        {
            return null;
        }

        return RunId.TryParse(correlation, out var run) ? run : null;
    }
}
