using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Audit;

/// <summary>Appends the record of an audited action to its tenant's chain (design 09, section 8.1; SEC-7): the port that every component which
/// performs an action of <see cref="AuditActions"/> calls. A record holds identifiers, counts and hashes, never content (SEC-13): message text,
/// tool arguments and results are named by their SHA-256. The record's trace is the current activity's when the draft names none. A write that
/// fails is retried; when it still fails, <see cref="WriteAsync"/> throws <c>store.unavailable</c>, and the action it belongs to does not
/// proceed (design 09, section 8.2).</summary>
/// <remarks>An action that belongs to no tenant is written to the chain of <see cref="TenantId.System"/>. The record of a model's tool call is
/// written by the step journal with the call's result, in one transaction (T4), not through this port; that of a call from another origin,
/// which has no row in the journal, is written through it.</remarks>
public interface IAuditWriter
{
    /// <summary>Appends a record to the tenant's chain.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="record">The record.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The record as stored, with its sequence and hashes.</returns>
    /// <exception cref="AgentException"><c>store.unavailable</c>: the record could not be written.</exception>
    ValueTask<AuditRecord> WriteAsync(TenantId tenant, AuditRecordDraft record, CancellationToken ct);
}
