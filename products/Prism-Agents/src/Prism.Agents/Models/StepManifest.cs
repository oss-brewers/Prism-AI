using System.Buffers;
using System.Text.Json;

namespace Prism.Agents.Models;

/// <summary>The step's request manifest (design 07, section 1; OBS-6): the tools the step offered (WP-2.5), with the parts the chain and the
/// context added by name, such as what the context providers supplied and what the context strategy did to the history.</summary>
internal static class StepManifest
{
    /// <summary>The manifest of a step.</summary>
    /// <param name="tools">The manifest of the tools offered, an object; none when no selection was made.</param>
    /// <param name="parts">The parts to add, by name; a name the tools' manifest has is not replaced.</param>
    /// <returns>The manifest; none when there is nothing to record.</returns>
    public static JsonElement? Compose(JsonElement? tools, IReadOnlyDictionary<string, JsonElement> parts)
    {
        ArgumentNullException.ThrowIfNull(parts);
        if (parts.Count == 0)
        {
            return tools;
        }

        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            w.WriteStartObject();
            var written = new HashSet<string>(StringComparer.Ordinal);
            if (tools is { ValueKind: JsonValueKind.Object } offered)
            {
                foreach (var property in offered.EnumerateObject())
                {
                    property.WriteTo(w);
                    written.Add(property.Name);
                }
            }

            foreach (var (name, value) in parts.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                if (written.Add(name))
                {
                    w.WritePropertyName(name);
                    value.WriteTo(w);
                }
            }

            w.WriteEndObject();
        }

        return JsonElement.Parse(buffer.WrittenSpan);
    }
}
