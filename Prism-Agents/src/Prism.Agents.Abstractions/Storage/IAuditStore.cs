using Prism.Agents.Tenancy;

namespace Prism.Agents.Storage;

/// <summary>The audit trail: one hash chain per tenant, append-only (design 02, section 3; SEC-7, SEC-14). The PostgreSQL store arrives with
/// WP-3.8; the in-memory store keeps the same chain.</summary>
public interface IAuditStore
{
    /// <summary>What the store says of itself.</summary>
    StoreDescriptor Descriptor { get; }

    /// <summary>Appends a record to the tenant's chain.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="record">The record.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The record as stored, with its sequence and hashes.</returns>
    ValueTask<AuditRecord> AppendAsync(TenantId tenant, AuditRecordDraft record, CancellationToken ct);

    /// <summary>Reads records of the tenant's chain, in order.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="range">Which records.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The records.</returns>
    IAsyncEnumerable<AuditRecord> ReadAsync(TenantId tenant, AuditRange range, CancellationToken ct);

    /// <summary>Verifies the tenant's chain, and reports the first broken link.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="range">Which records.</param>
    /// <param name="ct">Cancels the check.</param>
    /// <returns>The result.</returns>
    ValueTask<AuditVerification> VerifyAsync(TenantId tenant, AuditRange range, CancellationToken ct);
}
