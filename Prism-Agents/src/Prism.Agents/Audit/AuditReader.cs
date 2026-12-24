using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Claims;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Audit;

/// <summary>The audit reader a caller reaches (design 09, section 8.3; SEC-15): each member demands its permission through the authorisation
/// gate before it reads; an export and a verification are audited when done, in the tenant's chain, with the range and what was found.</summary>
internal sealed class AuditReader(AuthorizationGate gate, IAuditStore store, IAuditWriter writer, TimeProvider time) : IAuditReader
{
    /// <summary>The kind of target of an export's or a verification's record.</summary>
    public const string RangeTarget = "audit_range";

    public IAsyncEnumerable<AuditRecord> ReadAsync(ClaimsPrincipal caller, TenantId tenant, AuditRange range, CancellationToken ct)
    {
        Refuse(tenant);
        ArgumentNullException.ThrowIfNull(range);
        return ReadChainAsync(caller, tenant, range, ct);
    }

    public ValueTask ExportAsync(ClaimsPrincipal caller, TenantId tenant, AuditRange range, Stream destination, CancellationToken ct)
    {
        Refuse(tenant);
        return ExportChainAsync(caller, tenant, range, destination, ct);
    }

    public ValueTask<AuditVerification> VerifyAsync(ClaimsPrincipal caller, TenantId tenant, AuditRange range, CancellationToken ct)
    {
        Refuse(tenant);
        return VerifyChainAsync(caller, tenant, range, ct);
    }

    public IAsyncEnumerable<AuditRecord> ReadSystemAsync(ClaimsPrincipal caller, AuditRange range, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(range);
        return ReadChainAsync(caller, TenantId.System, range, ct);
    }

    public ValueTask ExportSystemAsync(ClaimsPrincipal caller, AuditRange range, Stream destination, CancellationToken ct) =>
        ExportChainAsync(caller, TenantId.System, range, destination, ct);

    public ValueTask<AuditVerification> VerifySystemAsync(ClaimsPrincipal caller, AuditRange range, CancellationToken ct) =>
        VerifyChainAsync(caller, TenantId.System, range, ct);

    /// <summary>The target of a range: <c>&lt;from&gt;..&lt;to&gt;</c>, with <c>end</c> for an open range.</summary>
    /// <param name="range">The range.</param>
    /// <returns>The target's identifier.</returns>
    public static string Target(AuditRange range) =>
        string.Create(CultureInfo.InvariantCulture, $"{range.FromSequence}..{(range.ToSequence is { } to ? Text(to) : "end")}");

    // The reserved tenant's chain is an operator's, reached through the members of the system scope (WP-9.4, R-22): refused here before any
    // permission is asked, so that an authorizer that ignores the tenant cannot hand it to a tenant's administrator.
    private static void Refuse(TenantId tenant)
    {
        if (tenant == TenantId.System)
        {
            throw new ArgumentException(
                $"The tenant '{TenantId.System}' is reserved: its chain is read, exported and verified through ReadSystemAsync, ExportSystemAsync and VerifySystemAsync, which ask in the system scope.",
                nameof(tenant));
        }
    }

    private async IAsyncEnumerable<AuditRecord> ReadChainAsync(ClaimsPrincipal caller, TenantId tenant, AuditRange range, [EnumeratorCancellation] CancellationToken ct)
    {
        await gate.DemandAsync(caller, tenant, Permissions.AuditRead, null, ct);
        await foreach (var record in store.ReadAsync(tenant, range, ct))
        {
            yield return record;
        }
    }

    private async ValueTask ExportChainAsync(ClaimsPrincipal caller, TenantId tenant, AuditRange range, Stream destination, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(range);
        ArgumentNullException.ThrowIfNull(destination);
        await gate.DemandAsync(caller, tenant, Permissions.AuditExport, null, ct);
        var summary = await AuditExport.WriteAsync(store, tenant, range, destination, time, ct);
        await writer.WriteAsync(tenant, Record(caller, AuditActions.AuditExport, range, AuditOutcomes.Succeeded, new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["records"] = Text(summary.Records),
            ["anchor_sequence"] = Text(summary.AnchorSequence),
            ["last_sequence"] = Text(summary.LastSequence),
            ["digest"] = summary.Digest,
        }), ct);
    }

    private async ValueTask<AuditVerification> VerifyChainAsync(ClaimsPrincipal caller, TenantId tenant, AuditRange range, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(range);
        await gate.DemandAsync(caller, tenant, Permissions.AuditVerify, null, ct);
        var result = await store.VerifyAsync(tenant, range, ct);
        var details = new Dictionary<string, string>(StringComparer.Ordinal) { ["checked"] = Text(result.Checked) };
        if (result.FirstBrokenSequence is { } broken)
        {
            details["first_broken_sequence"] = Text(broken);
        }

        await writer.WriteAsync(tenant, Record(caller, AuditActions.AuditVerify, range, result.Intact ? AuditOutcomes.Succeeded : AuditOutcomes.Failed, details), ct);
        return result;
    }

    private AuditRecordDraft Record(ClaimsPrincipal caller, string action, AuditRange range, string outcome, Dictionary<string, string> details) => new()
    {
        ActorKind = AuditActorKinds.User,
        ActorId = TenantAdministration.Actor(caller),
        Action = action,
        TargetKind = RangeTarget,
        TargetId = Target(range),
        Outcome = outcome,
        Details = details,
        At = time.GetUtcNow(),
    };

    private static string Text(long value) => value.ToString(CultureInfo.InvariantCulture);
}
