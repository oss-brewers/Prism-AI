using System.Security.Claims;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Audit;

/// <summary>Reads, exports and verifies a tenant's audit chain for a caller (design 09, section 8.3; SEC-15). Each member checks its permission
/// first, through the host's <c>IPermissionAuthorizer</c>: <c>audit.read</c>, <c>audit.export</c> and <c>audit.verify</c>; a refusal throws
/// <c>PermissionDeniedException</c> and is audited as <c>authorization.refused</c>. An export and a verification are themselves audited, as
/// <c>audit.export</c> and <c>audit.verify</c>, after they are done; when that record cannot be written, the operation fails with
/// <c>store.unavailable</c>.</summary>
/// <remarks>The members that take a tenant refuse the reserved tenant <see cref="TenantId.System"/> with an <see cref="ArgumentException"/>,
/// before any permission is asked: an authorizer that grants by role and does not look at the tenant would otherwise let a tenant's
/// administrator read the chain of the operations that belong to no tenant. That chain is an operator's, read through the members whose
/// names end in <c>System</c>, which ask for the permission in the system scope (WP-9.4, R-22). A host maps those members to an operator's
/// interface alone.</remarks>
public interface IAuditReader
{
    /// <summary>Reads the records of a range, in order, filtered by the range's action and run where it names them.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="range">Which records.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The records.</returns>
    IAsyncEnumerable<AuditRecord> ReadAsync(ClaimsPrincipal caller, TenantId tenant, AuditRange range, CancellationToken ct);

    /// <summary>Writes a range as an export: newline-delimited JSON, whose first line is the anchor of the range and whose last line seals it
    /// (the format of WP-3.8's record, <c>wp-3.8-audit-export-format.md</c>). An export of any range verifies by itself. The range may not
    /// filter: a filtered range would not be a chain.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="range">Which records.</param>
    /// <param name="destination">Where the export goes; left open.</param>
    /// <param name="ct">Cancels the export.</param>
    /// <returns>A task that completes when the export is written and audited.</returns>
    ValueTask ExportAsync(ClaimsPrincipal caller, TenantId tenant, AuditRange range, Stream destination, CancellationToken ct);

    /// <summary>Verifies a range of the chain, from its anchor where a purge left one, and reports the first broken link.</summary>
    /// <param name="caller">The caller.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="range">Which records; its filters are not applied.</param>
    /// <param name="ct">Cancels the check.</param>
    /// <returns>The result.</returns>
    ValueTask<AuditVerification> VerifyAsync(ClaimsPrincipal caller, TenantId tenant, AuditRange range, CancellationToken ct);

    /// <summary>Reads the records of a range of the system chain (<see cref="TenantId.System"/>), as <see cref="ReadAsync"/> does, after asking for
    /// <c>audit.read</c> in the system scope.</summary>
    /// <param name="caller">The caller, an operator.</param>
    /// <param name="range">Which records.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The records.</returns>
    IAsyncEnumerable<AuditRecord> ReadSystemAsync(ClaimsPrincipal caller, AuditRange range, CancellationToken ct);

    /// <summary>Writes a range of the system chain as an export, as <see cref="ExportAsync"/> does, after asking for <c>audit.export</c> in the
    /// system scope; the export is audited in the system chain.</summary>
    /// <param name="caller">The caller, an operator.</param>
    /// <param name="range">Which records.</param>
    /// <param name="destination">Where the export goes; left open.</param>
    /// <param name="ct">Cancels the export.</param>
    /// <returns>A task that completes when the export is written and audited.</returns>
    ValueTask ExportSystemAsync(ClaimsPrincipal caller, AuditRange range, Stream destination, CancellationToken ct);

    /// <summary>Verifies a range of the system chain, as <see cref="VerifyAsync"/> does, after asking for <c>audit.verify</c> in the system scope;
    /// the verification is audited in the system chain.</summary>
    /// <param name="caller">The caller, an operator.</param>
    /// <param name="range">Which records; its filters are not applied.</param>
    /// <param name="ct">Cancels the check.</param>
    /// <returns>The result.</returns>
    ValueTask<AuditVerification> VerifySystemAsync(ClaimsPrincipal caller, AuditRange range, CancellationToken ct);
}
