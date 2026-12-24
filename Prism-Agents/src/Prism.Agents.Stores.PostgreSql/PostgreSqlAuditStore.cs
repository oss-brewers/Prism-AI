using System.Runtime.CompilerServices;
using Prism.Agents.Audit;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql.Internal;
using Prism.Agents.Tenancy;
using static Prism.Agents.Stores.PostgreSql.Internal.Rows;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>The audit trail on PostgreSQL (design 02, section 4.7; design 09, section 8.2): one chain per tenant, appended by
/// <c>prism_agents.append_audit</c>, which locks the tenant's row of <c>audit_heads</c>, hashes from it and inserts, in one round trip. The hash is
/// the SHA-256 of the fields joined by U+001F (<see cref="AuditHash"/>), which the verifier recomputes from what it reads, from the anchor that
/// <c>prism_agents.purge_audit</c> leaves (WP-3.8).</summary>
internal sealed class PostgreSqlAuditStore(PostgreSqlDatabase db) : IAuditStore
{
    private static readonly string AppendCall = Call("append_audit", "text", "text", "timestamptz", "bigint", "text", "text", "text", "text", "text", "text",
        "text", "text", "text");

    public StoreDescriptor Descriptor => PostgreSqlStores.Descriptor;

    public async ValueTask<AuditRecord> AppendAsync(TenantId tenant, AuditRecordDraft record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        var t = Wire.Tenant(tenant);
        var a = Draft(record);
        return await db.RunAsync(tenant, "audit.append", async session =>
        {
            await using var batch = session.Command(AppendCall, t, a.Id, Wire.Utc(a.At), a.At.UtcTicks, a.ActorKind, a.ActorId, a.Action, a.TargetKind, a.TargetId,
                a.Outcome, a.Run, a.TraceId, a.Details);
            await using var reader = await session.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            return new AuditRecord
            {
                Tenant = tenant,
                Sequence = reader.GetInt64(0),
                Id = a.Id,
                ActorKind = a.ActorKind,
                ActorId = a.ActorId,
                Action = a.Action,
                TargetKind = a.TargetKind,
                TargetId = a.TargetId,
                Outcome = a.Outcome,
                Run = record.Run,
                TraceId = a.TraceId,
                Details = record.Details,
                At = a.At,
                PrevHash = Wire.Hex(reader.GetFieldValue<byte[]>(1)),
                Hash = Wire.Hex(reader.GetFieldValue<byte[]>(2)),
            };
        }, ct);
    }

    public async IAsyncEnumerable<AuditRecord> ReadAsync(TenantId tenant, AuditRange range, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(range);
        foreach (var record in await RangeAsync(tenant, range.FromSequence, range.ToSequence, range.Action, range.Run?.Value, "audit.read", ct))
        {
            ct.ThrowIfCancellationRequested();
            yield return record;
        }
    }

    // Verification walks from the anchor a purge left, when the range starts at or before it: the first record after the anchor links to the
    // anchor's hash. Otherwise it reads from the record before the range, whose hash the range's first record must hold.
    public async ValueTask<AuditVerification> VerifyAsync(TenantId tenant, AuditRange range, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(range);
        var (anchorSequence, anchorHash) = await AnchorAsync(tenant, ct);
        var from = Math.Max(Math.Max(1, range.FromSequence), anchorSequence + 1);
        var anchored = anchorSequence > 0 && from == anchorSequence + 1;
        var records = await RangeAsync(tenant, anchored ? from : from - 1, range.ToSequence, null, null, "audit.verify", ct);
        long checkedCount = 0;
        long previousSequence = from - 1;
        var previousHash = anchored ? anchorHash : string.Empty;
        foreach (var record in records)
        {
            if (record.Sequence < from)
            {
                previousHash = record.Hash;
                continue;
            }

            checkedCount++;
            var expected = previousSequence + 1;
            if (record.Sequence != expected)
            {
                return new AuditVerification(false, checkedCount, expected,
                    $"The record after {previousSequence} has the sequence {record.Sequence}, not {expected}: a record is missing or was inserted.");
            }

            if (record.Sequence > 1 && previousHash.Length == 0)
            {
                return new AuditVerification(false, checkedCount, record.Sequence, $"The record before {record.Sequence} is missing, so the record cannot be linked.");
            }

            if (!string.Equals(record.PrevHash, previousHash, StringComparison.Ordinal))
            {
                return new AuditVerification(false, checkedCount, record.Sequence, $"The record {record.Sequence} does not link to the record before it.");
            }

            if (!string.Equals(record.Hash, AuditChain.Hash(record), StringComparison.Ordinal))
            {
                return new AuditVerification(false, checkedCount, record.Sequence, $"The record {record.Sequence} does not match its hash: it was changed.");
            }

            previousHash = record.Hash;
            previousSequence = record.Sequence;
        }

        return new AuditVerification(true, checkedCount);
    }

    /// <summary>A draft as the schema keeps it: its time to the microsecond, its identifier made, its details in canonical form.</summary>
    internal static (string Id, DateTimeOffset At, string ActorKind, string ActorId, string Action, string TargetKind, string TargetId, string Outcome,
        string? Run, string? TraceId, string Details) Draft(AuditRecordDraft draft)
    {
        var at = Wire.Micro(draft.At);
        return (Guid.CreateVersion7(at).ToString("D"), at, draft.ActorKind, draft.ActorId, draft.Action, draft.TargetKind, draft.TargetId, draft.Outcome,
            draft.Run?.Value, draft.TraceId, StoreJson.Canonical(draft.Details));
    }

    private async Task<List<AuditRecord>> RangeAsync(TenantId tenant, long from, long? to, string? action, string? run, string operation, CancellationToken ct) =>
        await db.RunAsync(tenant, operation, async session =>
        {
            await using var batch = session.Command(
                $"SELECT {AuditColumns} FROM prism_agents.audit_records WHERE tenant_id = $1 AND sequence >= $2 AND ($3::bigint IS NULL OR sequence <= $3) " +
                "AND ($4::text IS NULL OR action = $4) AND ($5::text IS NULL OR run_id = $5) ORDER BY sequence, at",
                Wire.Tenant(tenant), from, Typed(NpgsqlTypes.NpgsqlDbType.Bigint, to), Typed(NpgsqlTypes.NpgsqlDbType.Text, action),
                Typed(NpgsqlTypes.NpgsqlDbType.Text, run));
            var records = new List<AuditRecord>();
            await using var reader = await session.ReadAsync(batch, ct);
            while (await reader.ReadAsync(ct))
            {
                records.Add(Rows.Audit(reader));
            }

            return records;
        }, ct);

    // The anchor of the tenant's chain: the sequence and hash of the last record a purge removed; (0, "") when nothing was purged.
    private async Task<(long Sequence, string Hash)> AnchorAsync(TenantId tenant, CancellationToken ct) =>
        await db.RunAsync(tenant, "audit.anchor", async session =>
        {
            await using var batch = session.Command(
                "SELECT anchor_sequence, anchor_hash FROM prism_agents.audit_heads WHERE tenant_id = $1 AND anchor_sequence IS NOT NULL", Wire.Tenant(tenant));
            await using var reader = await session.ReadAsync(batch, ct);
            return await reader.ReadAsync(ct) ? (reader.GetInt64(0), Wire.Hex(reader.GetFieldValue<byte[]>(1))) : (0L, string.Empty);
        }, ct);
}

/// <summary>The hash of an audit record (design 09, section 8.2): the lower-case hexadecimal SHA-256 of the UTF-8 of these fields joined by U+001F,
/// in this order: previous hash, tenant, sequence, time as UTC ticks, actor kind, actor id, action, target kind, target id, outcome, run id, trace
/// id, details as JSON with their keys in ordinal order. An absent run or trace is the empty string. <c>prism_agents.append_audit</c> computes the
/// same in SQL; this is the verifier's half.</summary>
internal static class AuditChain
{
    public static string Hash(AuditRecord record) => AuditHash.Compute(record);
}
