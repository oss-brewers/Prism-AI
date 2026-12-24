using System.Buffers;
using System.Security.Cryptography;
using System.Text.Json;

namespace Prism.Agents.Approvals;

/// <summary>The identity of a call's arguments as an approver edits them (design 08, section 4.2; WP-4.7): the SHA-256 of their canonical form,
/// with the properties of every object sorted by name, ordinally, and no whitespace. Two edits that differ only in the order of their keys or in
/// their spacing have one hash. A run host that stores a decision outside Prism-Agents stores this hash and never the edit.</summary>
public static class ApprovalArguments
{
    /// <summary>The SHA-256 of arguments in canonical form.</summary>
    /// <param name="arguments">The arguments.</param>
    /// <returns>The hash, in lower-case hexadecimal.</returns>
    public static string Sha256(JsonElement arguments)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, arguments);
        }

        return Convert.ToHexStringLower(SHA256.HashData(buffer.WrittenSpan));
    }

    private static void Write(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(property.Name);
                    Write(writer, property.Value);
                }

                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                {
                    Write(writer, item);
                }

                writer.WriteEndArray();
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }
}
