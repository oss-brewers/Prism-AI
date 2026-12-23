using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql.Internal;
using Prism.Agents.Tenancy;
using static Prism.Agents.Stores.PostgreSql.Internal.Rows;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>The audit trail on PostgreSQL (design 02, section 4.7; design 09, section 8.2): one chain per tenant, appended by
/// <c>prism_agents.append_audit</c>, which locks the tenant's row of <c>audit_heads</c>, hashes from it and inserts, in one round trip. The hash is
/// the SHA-256 of the fields joined by U+001F (<see cref="AuditChain"/>), which the verifier recomputes from what it reads. Anchors, export and the
/// independent verifier are WP-3.8's.</summary>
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
        foreach (var record in await RangeAsync(tenant, range.FromSequence, range.ToSequence, "audit.read", ct))
        {
            ct.ThrowIfCancellationRequested();
            yield return record;
        }
    }

    public async ValueTask<AuditVerification> VerifyAsync(TenantId tenant, AuditRange range, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(range);
        var from = Math.Max(1, range.FromSequence);
        var records = await RangeAsync(tenant, from - 1, range.ToSequence, "audit.verify", ct);
        long checkedCount = 0;
        long? previousSequence = from - 1;
        string previousHash = string.Empty;
        foreach (var record in records)
        {
            if (record.Sequence < from)
            {
                previousHash = record.Hash;
                continue;
            }

            checkedCount++;
            var expected = previousSequence.Value + 1;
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

    private async Task<List<AuditRecord>> RangeAsync(TenantId tenant, long from, long? to, string operation, CancellationToken ct) =>
        await db.RunAsync(tenant, operation, async session =>
        {
            await using var batch = session.Command(
                $"SELECT {AuditColumns} FROM prism_agents.audit_records WHERE tenant_id = $1 AND sequence >= $2 AND ($3::bigint IS NULL OR sequence <= $3) ORDER BY sequence",
                Wire.Tenant(tenant), from, Typed(NpgsqlTypes.NpgsqlDbType.Bigint, to));
            var records = new List<AuditRecord>();
            await using var reader = await session.ReadAsync(batch, ct);
            while (await reader.ReadAsync(ct))
            {
                records.Add(Audit(reader));
            }

            return records;
        }, ct);
}

/// <summary>The hash of an audit record (design 09, section 8.2): the lower-case hexadecimal SHA-256 of the UTF-8 of these fields joined by U+001F,
/// in this order: previous hash, tenant, sequence, time as UTC ticks, actor kind, actor id, action, target kind, target id, outcome, run id, trace
/// id, details as JSON with their keys in ordinal order. An absent run or trace is the empty string. <c>prism_agents.append_audit</c> computes the
/// same in SQL; this is the verifier's half.</summary>
internal static class AuditChain
{
    public static string Hash(AuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var text = string.Join('\u001f', record.PrevHash, record.Tenant.Value, Wire.Text(record.Sequence), record.At.UtcTicks.ToString(CultureInfo.InvariantCulture),
            record.ActorKind, record.ActorId, record.Action, record.TargetKind, record.TargetId, record.Outcome, record.Run?.Value ?? string.Empty,
            record.TraceId ?? string.Empty, StoreJson.Canonical(record.Details));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }
}
