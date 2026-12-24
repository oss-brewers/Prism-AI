using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Prism.Agents.Storage;

namespace Prism.Agents.Audit;

/// <summary>The hash rule of the audit chain (design 09, section 8.2; SEC-14), which every store and every verifier applies: the lower-case
/// hexadecimal SHA-256 of the UTF-8 of these fields joined by the character U+001F, in this order: previous hash, tenant, sequence, time as UTC
/// ticks, actor kind, actor id, action, target kind, target id, outcome, run id, trace id, details. An absent run or trace is the empty string.
/// The details are a JSON object of strings with their keys in ordinal order, written as <see cref="Utf8JsonWriter"/> writes by default: no
/// space; a backslash, a line feed, a carriage return, a tab, a backspace and a form feed as <c>\\</c>, <c>\n</c>, <c>\r</c>, <c>\t</c>,
/// <c>\b</c> and <c>\f</c>; and every other character outside U+0020 to U+007E, and each of <c>"</c>, <c>&amp;</c>, <c>'</c>, <c>+</c>,
/// <c>&lt;</c>, <c>&gt;</c> and <c>`</c>, as <c>\uXXXX</c> of its UTF-16 code units with upper-case hexadecimal digits. The first record's
/// previous hash is the empty string, or the anchor's hash after
/// a purge.</summary>
public static class AuditHash
{
    /// <summary>The character that joins the fields.</summary>
    public const char Separator = '\u001f';

    /// <summary>The hash of a record, from its fields and its previous hash; its own <see cref="AuditRecord.Hash"/> is not read.</summary>
    /// <param name="record">The record.</param>
    /// <returns>The lower-case hexadecimal SHA-256.</returns>
    public static string Compute(AuditRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return Compute(record.PrevHash, record.Tenant.Value, record.Sequence, record.At.UtcTicks, record.ActorKind, record.ActorId, record.Action,
            record.TargetKind, record.TargetId, record.Outcome, record.Run?.Value, record.TraceId, record.Details);
    }

    /// <summary>The hash of a record given field by field, as a verifier that holds no <see cref="AuditRecord"/> computes it.</summary>
    /// <param name="previousHash">The previous record's hash; empty for the first.</param>
    /// <param name="tenant">The tenant.</param>
    /// <param name="sequence">The sequence.</param>
    /// <param name="atUtcTicks">The time, as UTC ticks.</param>
    /// <param name="actorKind">The actor's kind.</param>
    /// <param name="actorId">The actor.</param>
    /// <param name="action">The action.</param>
    /// <param name="targetKind">The target's kind.</param>
    /// <param name="targetId">The target.</param>
    /// <param name="outcome">The outcome.</param>
    /// <param name="run">The run, or null.</param>
    /// <param name="traceId">The trace, or null.</param>
    /// <param name="details">The details.</param>
    /// <returns>The lower-case hexadecimal SHA-256.</returns>
    public static string Compute(string previousHash, string tenant, long sequence, long atUtcTicks, string actorKind, string actorId, string action,
        string targetKind, string targetId, string outcome, string? run, string? traceId, IReadOnlyDictionary<string, string> details)
    {
        var text = string.Join(Separator, previousHash, tenant, sequence.ToString(CultureInfo.InvariantCulture), atUtcTicks.ToString(CultureInfo.InvariantCulture),
            actorKind, actorId, action, targetKind, targetId, outcome, run ?? string.Empty, traceId ?? string.Empty, CanonicalDetails(details));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>The canonical text of a record's details: a JSON object of strings, keys in ordinal order, with the default escaping of
    /// <see cref="Utf8JsonWriter"/>.</summary>
    /// <param name="details">The details.</param>
    /// <returns>The text.</returns>
    public static string CanonicalDetails(IReadOnlyDictionary<string, string> details)
    {
        ArgumentNullException.ThrowIfNull(details);
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (key, value) in details.OrderBy(d => d.Key, StringComparer.Ordinal))
            {
                writer.WriteString(key, value);
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }
}
