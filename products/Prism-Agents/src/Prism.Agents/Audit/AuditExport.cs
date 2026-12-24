using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Audit;

/// <summary>What an export wrote.</summary>
/// <param name="Records">The records written.</param>
/// <param name="AnchorSequence">The sequence before the first record: the anchor's.</param>
/// <param name="LastSequence">The last record's sequence, or the anchor's when the range was empty.</param>
/// <param name="Digest">The SHA-256 of every line before the last, as the last line states it.</param>
public sealed record AuditExportSummary(long Records, long AnchorSequence, long LastSequence, string Digest);

/// <summary>The export of a range of a tenant's audit chain, and its verification (design 09, section 8.3; SEC-15). An export is UTF-8,
/// newline-delimited JSON, oldest first: a first line of kind <c>anchor</c> that states the format, the tenant, the range and the anchor (the
/// sequence before the first record and that record's previous hash); one line of kind <c>record</c> for each record, with every field of design
/// 09, section 8.2; and a last line of kind <c>end</c> with the count, the last sequence and hash, and the SHA-256 of every byte before it. The
/// format is documented in WP-3.8's record (<c>wp-3.8-audit-export-format.md</c>), from which a verifier that shares no code with this one was
/// written: an export verifies with nothing else.</summary>
public static class AuditExport
{
    /// <summary>The value of <c>format</c> on the first line.</summary>
    public const string Format = "prism-agents-audit";

    /// <summary>The version of the format.</summary>
    public const int Version = 1;

    private const string HashRule = "sha256(utf8(join(U+001F, prev_hash, tenant, sequence, at_ticks, actor_kind, actor_id, action, target_kind, target_id, outcome, run_id, trace_id, canonical(details))))";

    /// <summary>Writes a range of a tenant's chain to a stream, as the store reads it. The range may not filter.</summary>
    /// <param name="store">The audit store.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="range">Which records.</param>
    /// <param name="destination">Where the export goes; left open.</param>
    /// <param name="time">The clock of <c>exported_at</c>.</param>
    /// <param name="ct">Cancels the export.</param>
    /// <returns>What was written.</returns>
    /// <exception cref="ArgumentException">The range filters by action or run.</exception>
    public static async ValueTask<AuditExportSummary> WriteAsync(IAuditStore store, TenantId tenant, AuditRange range, Stream destination, TimeProvider time,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(range);
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(time);
        if (range.Filters)
        {
            throw new ArgumentException("An export is a chain, and a range filtered by action or run is not: export the range unfiltered.", nameof(range));
        }

        var records = new List<AuditRecord>();
        await foreach (var record in store.ReadAsync(tenant, range, ct))
        {
            records.Add(record);
        }

        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var anchorSequence = records.Count > 0 ? records[0].Sequence - 1 : Math.Max(0, range.FromSequence - 1);
        await LineAsync(destination, digest, w =>
        {
            w.WriteString("kind", "anchor");
            w.WriteString("format", Format);
            w.WriteNumber("version", Version);
            w.WriteString("tenant", tenant.Value);
            w.WriteNumber("from_sequence", range.FromSequence);
            if (range.ToSequence is { } to)
            {
                w.WriteNumber("to_sequence", to);
            }
            else
            {
                w.WriteNull("to_sequence");
            }

            w.WriteNumber("anchor_sequence", anchorSequence);
            w.WriteString("anchor_hash", records.Count > 0 ? records[0].PrevHash : string.Empty);
            w.WriteString("hash_rule", HashRule);
            w.WriteString("exported_at", time.GetUtcNow().ToString("O", CultureInfo.InvariantCulture));
        }, ct);

        foreach (var record in records)
        {
            await LineAsync(destination, digest, w => WriteRecord(w, record), ct);
        }

        var sealedDigest = Convert.ToHexStringLower(digest.GetHashAndReset());
        var last = records.Count > 0 ? records[^1] : null;
        await LineAsync(destination, null, w =>
        {
            w.WriteString("kind", "end");
            w.WriteNumber("records", records.Count);
            w.WriteNumber("last_sequence", last?.Sequence ?? anchorSequence);
            w.WriteString("last_hash", last?.Hash ?? string.Empty);
            w.WriteString("digest", sealedDigest);
        }, ct);
        await destination.FlushAsync(ct);
        return new AuditExportSummary(records.Count, anchorSequence, last?.Sequence ?? anchorSequence, sealedDigest);
    }

    /// <summary>Verifies an export by itself: each record links to the one before it from the anchor, with no gap, and matches its hash; the last
    /// line counts the records and seals every byte before it. The first broken sequence is named.</summary>
    /// <param name="source">The export.</param>
    /// <param name="ct">Cancels the check.</param>
    /// <returns>The result.</returns>
    public static async ValueTask<AuditVerification> VerifyAsync(Stream source, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(source);
        using var buffer = new MemoryStream();
        await source.CopyToAsync(buffer, ct);
        return Verify(buffer.ToArray());
    }

    private static AuditVerification Verify(byte[] bytes)
    {
        var lines = Split(bytes);
        if (lines.Count == 0)
        {
            return new AuditVerification(false, 0, null, "The file is empty: it is not an export of the audit trail.");
        }

        using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        string tenant;
        long expected;
        string previous;
        try
        {
            using var header = JsonDocument.Parse(lines[0]);
            var h = header.RootElement;
            if (Str(h, "kind") != "anchor" || Str(h, "format") != Format || h.GetProperty("version").GetInt32() != Version)
            {
                return new AuditVerification(false, 0, null, $"The first line is not the anchor of an export of format '{Format}', version {Version}.");
            }

            tenant = Str(h, "tenant") ?? throw new FormatException("The anchor names no tenant.");
            expected = h.GetProperty("anchor_sequence").GetInt64() + 1;
            previous = Str(h, "anchor_hash") ?? throw new FormatException("The anchor has no hash.");
        }
        catch (Exception e) when (e is JsonException or FormatException or KeyNotFoundException or InvalidOperationException)
        {
            return new AuditVerification(false, 0, null, $"The first line is not the anchor of an export: {e.Message}");
        }

        digest.AppendData(lines[0]);
        digest.AppendData("\n"u8);
        long checkedCount = 0;
        for (var i = 1; i < lines.Count; i++)
        {
            JsonElement line;
            try
            {
                using var document = JsonDocument.Parse(lines[i]);
                line = document.RootElement.Clone();
            }
            catch (JsonException e)
            {
                return new AuditVerification(false, checkedCount, expected, $"Line {i + 1} is not JSON: {e.Message}");
            }

            switch (Str(line, "kind"))
            {
                case "record":
                    checkedCount++;
                    if (Check(line, tenant, expected, previous) is { } fault)
                    {
                        return new AuditVerification(false, checkedCount, fault.Sequence, fault.Reason);
                    }

                    previous = Str(line, "hash")!;
                    expected++;
                    digest.AppendData(lines[i]);
                    digest.AppendData("\n"u8);
                    break;
                case "end":
                    if (i != lines.Count - 1)
                    {
                        return new AuditVerification(false, checkedCount, expected, $"Line {i + 2} follows the end of the export.");
                    }

                    return End(line, checkedCount, expected - 1, previous, Convert.ToHexStringLower(digest.GetHashAndReset()));
                default:
                    return new AuditVerification(false, checkedCount, expected, $"Line {i + 1} is neither a record nor the end of the export.");
            }
        }

        return new AuditVerification(false, checkedCount, expected, "The export has no end line: it was cut short, and records may be missing after the last one.");
    }

    private static (long Sequence, string Reason)? Check(JsonElement line, string tenant, long expected, string previous)
    {
        try
        {
            var sequence = line.GetProperty("sequence").GetInt64();
            if (sequence != expected)
            {
                return (expected, $"The record after {expected - 1} has the sequence {sequence}, not {expected}: a record is missing, was inserted or was moved.");
            }

            if (Str(line, "tenant") != tenant)
            {
                return (sequence, $"The record {sequence} belongs to another tenant than the export's.");
            }

            if (Str(line, "prev_hash") != previous)
            {
                return (sequence, $"The record {sequence} does not link to the record before it.");
            }

            var ticks = line.GetProperty("at_ticks").GetInt64();
            if (DateTimeOffset.Parse(Str(line, "at")!, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind).UtcTicks != ticks)
            {
                return (sequence, $"The record {sequence} states two different times.");
            }

            var details = line.GetProperty("details").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString()!, StringComparer.Ordinal);
            var hash = AuditHash.Compute(previous, tenant, sequence, ticks, Str(line, "actor_kind")!, Str(line, "actor_id")!, Str(line, "action")!,
                Str(line, "target_kind")!, Str(line, "target_id")!, Str(line, "outcome")!, Str(line, "run_id"), Str(line, "trace_id"), details);
            return Str(line, "hash") == hash ? null : (sequence, $"The record {sequence} does not match its hash: it was changed.");
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException or ArgumentNullException)
        {
            return (expected, $"The record expected at {expected} is incomplete: {e.Message}");
        }
    }

    private static AuditVerification End(JsonElement line, long count, long lastSequence, string lastHash, string digest)
    {
        try
        {
            if (line.GetProperty("records").GetInt64() != count || line.GetProperty("last_sequence").GetInt64() != lastSequence || Str(line, "last_hash") != lastHash)
            {
                return new AuditVerification(false, count, lastSequence + 1,
                    $"The end line counts {line.GetProperty("records").GetInt64()} records to {line.GetProperty("last_sequence").GetInt64()}; the export holds {count} to {lastSequence}: records were removed or added at its end.");
            }

            return Str(line, "digest") == digest
                ? new AuditVerification(true, count)
                : new AuditVerification(false, count, null, "The export's digest does not match its lines: a line was changed outside what the chain's hashes cover.");
        }
        catch (Exception e) when (e is KeyNotFoundException or InvalidOperationException or FormatException)
        {
            return new AuditVerification(false, count, null, $"The end line is incomplete: {e.Message}");
        }
    }

    private static void WriteRecord(Utf8JsonWriter w, AuditRecord record)
    {
        w.WriteString("kind", "record");
        w.WriteString("tenant", record.Tenant.Value);
        w.WriteNumber("sequence", record.Sequence);
        w.WriteString("id", record.Id);
        w.WriteString("at", record.At.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        w.WriteNumber("at_ticks", record.At.UtcTicks);
        w.WriteString("actor_kind", record.ActorKind);
        w.WriteString("actor_id", record.ActorId);
        w.WriteString("action", record.Action);
        w.WriteString("target_kind", record.TargetKind);
        w.WriteString("target_id", record.TargetId);
        w.WriteString("outcome", record.Outcome);
        w.WriteString("run_id", record.Run?.Value);
        w.WriteString("trace_id", record.TraceId);
        w.WriteStartObject("details");
        foreach (var (key, value) in record.Details.OrderBy(d => d.Key, StringComparer.Ordinal))
        {
            w.WriteString(key, value);
        }

        w.WriteEndObject();
        w.WriteString("prev_hash", record.PrevHash);
        w.WriteString("hash", record.Hash);
    }

    private static async ValueTask LineAsync(Stream destination, IncrementalHash? digest, Action<Utf8JsonWriter> write, CancellationToken ct)
    {
        using var line = new MemoryStream();
        using (var writer = new Utf8JsonWriter(line))
        {
            writer.WriteStartObject();
            write(writer);
            writer.WriteEndObject();
        }

        line.WriteByte((byte)'\n');
        var bytes = line.ToArray();
        digest?.AppendData(bytes);
        await destination.WriteAsync(bytes, ct);
    }

    private static string? Str(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    // The lines of the file, without their line feeds; a last empty line, after the final line feed, is not a line.
    private static List<byte[]> Split(byte[] bytes)
    {
        var lines = new List<byte[]>();
        var start = 0;
        for (var i = 0; i < bytes.Length; i++)
        {
            if (bytes[i] == (byte)'\n')
            {
                lines.Add(bytes[start..i]);
                start = i + 1;
            }
        }

        if (start < bytes.Length)
        {
            lines.Add(bytes[start..]);
        }

        return lines;
    }
}
