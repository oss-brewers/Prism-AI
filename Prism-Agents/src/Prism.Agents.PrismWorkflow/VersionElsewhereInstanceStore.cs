using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace Prism.Agents.PrismWorkflow;

/// <summary>Keeps a claim that a process gave back because it does not hold the run's agent version from using up one of the instance's attempts
/// (design 08, section 3.9; STO-7; WP-9.3). During a rolling upgrade two builds share the instances, and Prism AI Workflow's dispatcher hands a run
/// of the new version to the old build as readily as to the new; <see cref="AgentRunWorkflowSource"/> then throws, and Prism AI Workflow schedules
/// a retry and counts an attempt. Counted, three such claims in a row ended a healthy run with <c>host.retries_exhausted</c>
/// (<c>RollingUpgradeTests</c>). This decorator leaves the attempt count of that one reschedule as it was; the claim is still rescheduled, with
/// the first backoff, until a process that holds the version takes it or the grace ends and the lookup answers that the version is gone.
/// Every other member is the inner store's. Interim, until Prism AI Workflow lets a source say "not here" without a retry (STATUS.md, section 2,
/// <c>PW-ELSEWHERE</c>).</summary>
internal sealed class VersionElsewhereInstanceStore(IInstanceStore inner) : IInstanceStore
{
    // Prism AI Workflow describes the error of a reschedule as "<type name>: <message>".
    private const string Marker = nameof(AgentVersionElsewhereException) + ":";

    /// <summary>The store this one decorates: the host's own, or Prism AI Workflow's default.</summary>
    internal IInstanceStore Inner => inner;

    public ValueTask<bool> UpdateAsync(string instanceId, Action<InstanceMutation> mutate, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mutate);
        return inner.UpdateAsync(instanceId, m =>
        {
            mutate(m);
            if (m.Status == InstanceStatus.RetryScheduled && m.TerminalReason?.StartsWith(Marker, StringComparison.Ordinal) == true)
            {
                m.AttemptCount = null;
            }
        }, cancellationToken);
    }

    public ValueTask<WorkflowInstance> CreateAsync(CreateInstanceRequest request, CancellationToken cancellationToken) => inner.CreateAsync(request, cancellationToken);

    public ValueTask<WorkflowInstance?> GetAsync(string instanceId, CancellationToken cancellationToken) => inner.GetAsync(instanceId, cancellationToken);

    public ValueTask<WorkflowInstance?> FindByIdempotencyKeyAsync(string tenantId, string idempotencyKey, CancellationToken cancellationToken) =>
        inner.FindByIdempotencyKeyAsync(tenantId, idempotencyKey, cancellationToken);

    public ValueTask<Page<WorkflowInstance>> QueryAsync(InstanceQuery query, CancellationToken cancellationToken) => inner.QueryAsync(query, cancellationToken);

    public ValueTask<bool> TryTransitionAsync(string instanceId, InstanceStatus from, InstanceStatus to, Action<InstanceMutation>? mutate, CancellationToken cancellationToken) =>
        inner.TryTransitionAsync(instanceId, from, to, mutate, cancellationToken);

    public ValueTask<IReadOnlyList<WorkflowInstance>> ClaimAsync(string replicaId, int max, TimeSpan leaseDuration, DateTimeOffset now, CancellationToken cancellationToken) =>
        inner.ClaimAsync(replicaId, max, leaseDuration, now, cancellationToken);

    public ValueTask<IReadOnlyList<WorkflowInstance>> ClaimAsync(string replicaId, int max, TimeSpan leaseDuration, DateTimeOffset now, InstanceClaimOptions options,
        CancellationToken cancellationToken) => inner.ClaimAsync(replicaId, max, leaseDuration, now, options, cancellationToken);

    public ValueTask<bool> RenewLeaseAsync(string instanceId, string replicaId, TimeSpan leaseDuration, CancellationToken cancellationToken) =>
        inner.RenewLeaseAsync(instanceId, replicaId, leaseDuration, cancellationToken);

    public ValueTask ReleaseLeaseAsync(string instanceId, string replicaId, CancellationToken cancellationToken) => inner.ReleaseLeaseAsync(instanceId, replicaId, cancellationToken);

    public ValueTask<int> DeleteForInstanceAsync(string tenantId, string instanceId, CancellationToken cancellationToken) =>
        inner.DeleteForInstanceAsync(tenantId, instanceId, cancellationToken);

    public ValueTask<int> DeleteForTenantAsync(string tenantId, CancellationToken cancellationToken) => inner.DeleteForTenantAsync(tenantId, cancellationToken);
}
