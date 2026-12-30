using System.Text.Json;

namespace Prism.Studio.Apps.Management;

/// <summary>Reads the form a design version's Start node declares (design 04, section 5.3): <c>inputs</c> in the configuration of the node of type
/// <c>begin</c>, an array of <c>{ name, label, type, required, options }</c>. It reads the fields as the runtime's Start node does when it checks a
/// run's input against the form: a field without a name is left out, a type that is not said is text, and a field is required only when it says
/// so.</summary>
internal static class AppInputs
{
    /// <summary>The form of a version's document; null when the document has no Start node or its Start node declares no field.</summary>
    public static AppInputView? Of(int version, string document)
    {
        JsonDocument parsed;
        try
        {
            parsed = JsonDocument.Parse(document);
        }
        catch (JsonException)
        {
            return null;
        }

        using (parsed)
        {
            if (parsed.RootElement.ValueKind != JsonValueKind.Object || !parsed.RootElement.TryGetProperty("nodes", out var nodes) || nodes.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var begin = nodes.EnumerateArray().FirstOrDefault(node => node.ValueKind == JsonValueKind.Object && Text(node, "type") == "begin");
            if (begin.ValueKind != JsonValueKind.Object || !begin.TryGetProperty("config", out var config) || config.ValueKind != JsonValueKind.Object
                || !config.TryGetProperty("inputs", out var inputs) || inputs.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var fields = inputs.EnumerateArray()
                .Where(field => field.ValueKind == JsonValueKind.Object && Text(field, "name") is { Length: > 0 })
                .Select(field => new AppInputFieldView
                {
                    Name = Text(field, "name")!,
                    Type = Text(field, "type") ?? "text",
                    Required = field.TryGetProperty("required", out var required) && required.ValueKind == JsonValueKind.True,
                    Label = Text(field, "label"),
                    Description = Text(field, "description"),
                    Options = field.TryGetProperty("options", out var options) && options.ValueKind == JsonValueKind.Array
                        ? [.. options.EnumerateArray().Where(option => option.ValueKind == JsonValueKind.String).Select(option => option.GetString()!)]
                        : [],
                })
                .ToList();
            return fields.Count == 0 ? null : new AppInputView { Version = version, Mode = Text(config, "mode") ?? "conversational", Fields = fields };
        }
    }

    private static string? Text(JsonElement value, string property) =>
        value.TryGetProperty(property, out var found) && found.ValueKind == JsonValueKind.String ? found.GetString() : null;
}
