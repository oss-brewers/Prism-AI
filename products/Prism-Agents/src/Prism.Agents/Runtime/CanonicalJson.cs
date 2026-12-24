using System.Buffers;
using System.Text;
using System.Text.Json;

namespace Prism.Agents.Runtime;

/// <summary>JSON in canonical form (design 04, section 6): objects with their properties sorted by name, ordinally, at every depth, and no
/// whitespace. Two arguments that differ only in the order of their keys or in their spacing have one canonical form.</summary>
internal static class CanonicalJson
{
    /// <summary>The canonical text of a value.</summary>
    /// <param name="value">The value.</param>
    /// <returns>The text.</returns>
    public static string Write(JsonElement value)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, value);
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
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
