using System.Runtime.CompilerServices;
using System.Text.Json;
using Prism.Agents.Tenancy;
using static Prism.Agents.Storage.InMemory.InMemoryStoreState;

namespace Prism.Agents.Storage.InMemory;

/// <summary>The audit trail, in memory (design 02, section 11): one hash chain per tenant, as the durable store keeps it, so that verification
/// finds a changed, a removed or an inserted record. Append-only: it offers no update and no delete.</summary>
public sealed class InMemoryAuditStore : IAuditStore
{
    private readonly InMemoryStoreState _state;

    internal InMemoryAuditStore(InMemoryStoreState state) => _state = state;

    /// <inheritdoc />
    public StoreDescriptor Descriptor => InMemoryStores.Descriptor;

    /// <inheritdoc />
    public ValueTask<AuditRecord> AppendAsync(TenantId tenant, AuditRecordDraft record, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(record);
        ct.ThrowIfCancellationRequested();
        lock (_state.Gate)
        {
            return ValueTask.FromResult(Append(_state.For(tenant), tenant, record));
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<AuditRecord> ReadAsync(TenantId tenant, AuditRange range, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(range);
        List<AuditRecord> records;
        lock (_state.Gate)
        {
            records = Select(_state.Find(tenant), range);
        }

        foreach (var record in records)
        {
            ct.ThrowIfCancellationRequested();
            yield return record;
        }

        await Task.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<AuditVerification> VerifyAsync(TenantId tenant, AuditRange range, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(range);
        ct.ThrowIfCancellationRequested();
        List<AuditRecord> all;
        lock (_state.Gate)
        {
            all = [.. _state.Find(tenant)?.Audit ?? []];
        }

        return ValueTask.FromResult(Verify(all, range));
    }

    // Callers hold the gate.
    internal static AuditRecord Append(TenantData data, TenantId tenant, AuditRecordDraft draft)
    {
        var previous = data.Audit.Count == 0 ? null : data.Audit[^1];
        var record = new AuditRecord
        {
            Tenant = tenant,
            Sequence = (previous?.Sequence ?? 0) + 1,
            Id = Guid.CreateVersion7(draft.At).ToString("D"),
            ActorKind = draft.ActorKind,
            ActorId = draft.ActorId,
            Action = draft.Action,
            TargetKind = draft.TargetKind,
            TargetId = draft.TargetId,
            Outcome = draft.Outcome,
            Run = draft.Run,
            TraceId = draft.TraceId,
            Details = draft.Details,
            At = draft.At,
            PrevHash = previous?.Hash ?? string.Empty,
            Hash = string.Empty,
        };
        record = record with { Hash = HashOf(record) };
        data.Audit.Add(record);
        return record;
    }

    // The hash of a record: the SHA-256 of the previous hash and the record's fields, in a canonical JSON form.
    internal static string HashOf(AuditRecord record)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("prev_hash", record.PrevHash);
            writer.WriteString("tenant", record.Tenant.Value);
            writer.WriteNumber("sequence", record.Sequence);
            writer.WriteString("id", record.Id);
            writer.WriteString("actor_kind", record.ActorKind);
            writer.WriteString("actor_id", record.ActorId);
            writer.WriteString("action", record.Action);
            writer.WriteString("target_kind", record.TargetKind);
            writer.WriteString("target_id", record.TargetId);
            writer.WriteString("outcome", record.Outcome);
            writer.WriteString("run", record.Run?.Value);
            writer.WriteString("trace_id", record.TraceId);
            writer.WriteNumber("at", record.At.UtcTicks);
            writer.WriteStartObject("details");
            foreach (var (key, value) in record.Details.OrderBy(d => d.Key, StringComparer.Ordinal))
            {
                writer.WriteString(key, value);
            }

            writer.WriteEndObject();
            writer.WriteEndObject();
        }

        return Sha256(buffer.ToArray());
    }

    internal static AuditVerification Verify(IReadOnlyList<AuditRecord> all, AuditRange range)
    {
        long checkedCount = 0;
        string? previousHash = null;
        long? previousSequence = null;
        foreach (var record in all)
        {
            var inRange = record.Sequence >= range.FromSequence && (range.ToSequence is not { } to || record.Sequence <= to);
            if (inRange)
            {
                checkedCount++;
                var expected = (previousSequence ?? 0) + 1;
                if (record.Sequence != expected)
                {
                    return new AuditVerification(false, checkedCount, expected,
                        $"The record after {previousSequence ?? 0} has the sequence {record.Sequence}, not {expected}: a record is missing or was inserted.");
                }

                if (!string.Equals(record.PrevHash, previousHash ?? string.Empty, StringComparison.Ordinal))
                {
                    return new AuditVerification(false, checkedCount, record.Sequence, $"The record {record.Sequence} does not link to the record before it.");
                }

                if (!string.Equals(record.Hash, HashOf(record), StringComparison.Ordinal))
                {
                    return new AuditVerification(false, checkedCount, record.Sequence, $"The record {record.Sequence} does not match its hash: it was changed.");
                }
            }

            previousHash = record.Hash;
            previousSequence = record.Sequence;
        }

        return new AuditVerification(true, checkedCount);
    }

    private static List<AuditRecord> Select(TenantData? data, AuditRange range) =>
        data?.Audit.Where(r => r.Sequence >= range.FromSequence && (range.ToSequence is not { } to || r.Sequence <= to)).ToList() ?? [];

    // Test access: tampers with the chain to show that verification finds it. Not part of the store's contract.
    internal void Tamper(TenantId tenant, Action<List<AuditRecord>> change)
    {
        lock (_state.Gate)
        {
            change(_state.For(tenant).Audit);
        }
    }
}
