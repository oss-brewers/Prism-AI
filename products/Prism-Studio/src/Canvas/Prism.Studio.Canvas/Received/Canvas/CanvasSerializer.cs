using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace PrismRag.AI.Canvas;

/// <summary>A canvas document that cannot be read: it is not JSON, holds a property the schema does not know, or has a version no upgrader reaches.</summary>
public sealed class CanvasFormatException : Exception
{
    /// <summary>Creates the exception.</summary>
    public CanvasFormatException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public CanvasFormatException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and its cause.</summary>
    public CanvasFormatException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Reads and writes canvas documents. Reading is strict: a property the schema does not know is refused, and an older
/// version is upgraded first. Writing is canonical: object properties in ordinal order at every depth and no
/// whitespace, so that two documents that mean the same are the same text. The definition hash is the SHA-256 of the
/// canonical text without the layout.
/// </summary>
public static class CanvasSerializer
{
    private static readonly JsonSerializerOptions _options = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    /// <summary>Reads a document, upgrading it to the current version.</summary>
    /// <exception cref="CanvasFormatException">The document cannot be read.</exception>
    public static CanvasDocument Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new CanvasFormatException($"The canvas is not valid JSON: {exception.Message}", exception);
        }

        if (node is not JsonObject document)
        {
            throw new CanvasFormatException("A canvas is a JSON object.");
        }

        var upgraded = CanvasUpgrader.Upgrade(document);
        try
        {
            return upgraded.Deserialize<CanvasDocument>(_options) ?? throw new CanvasFormatException("A canvas is a JSON object.");
        }
        catch (JsonException exception)
        {
            throw new CanvasFormatException($"The canvas does not follow the schema {CanvasDocument.CurrentSchemaVersion}: {exception.Message}", exception);
        }
    }

    /// <summary>The canonical text of a document.</summary>
    public static string Serialize(CanvasDocument document) => Canonical(ToNode(document));

    /// <summary>The definition hash: the SHA-256, in lower-case hexadecimal, of the canonical text without the layout.</summary>
    public static string DefinitionHash(CanvasDocument document)
    {
        var node = ToNode(document);
        node.Remove("layout");
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Canonical(node))));
    }

    private static JsonObject ToNode(CanvasDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonSerializer.SerializeToNode(document, _options)!.AsObject();
    }

    private static string Canonical(JsonNode node)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            Write(writer, node);
        }

        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static void Write(Utf8JsonWriter writer, JsonNode? node)
    {
        switch (node)
        {
            case null:
                writer.WriteNullValue();
                break;
            case JsonObject value:
                writer.WriteStartObject();
                foreach (var (name, child) in value.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(name);
                    Write(writer, child);
                }

                writer.WriteEndObject();
                break;
            case JsonArray items:
                writer.WriteStartArray();
                foreach (var item in items)
                {
                    Write(writer, item);
                }

                writer.WriteEndArray();
                break;
            default:
                // A number is written as it was read, so 1.0 stays 1.0; a string or a boolean as its value.
                var element = node.AsValue().GetValue<JsonElement>();
                if (element.ValueKind == JsonValueKind.Number)
                {
                    writer.WriteRawValue(element.GetRawText());
                }
                else
                {
                    element.WriteTo(writer);
                }

                break;
        }
    }
}

/// <summary>
/// Brings an older document to the current schema, one version at a time (NFR-COMP-002). Version 1.0 is the first,
/// so the chain is empty; an upgrader for a later version is added here, from the version it reads.
/// </summary>
public static class CanvasUpgrader
{
    private static readonly Dictionary<string, (string To, Func<JsonObject, JsonObject> Upgrade)> _steps = new(StringComparer.Ordinal);

    /// <summary>The versions the reader accepts, oldest first.</summary>
    public static IReadOnlyList<string> SupportedVersions { get; } = [.. _steps.Keys, CanvasDocument.CurrentSchemaVersion];

    /// <summary>Upgrades a document to the current version.</summary>
    /// <exception cref="CanvasFormatException">The version is missing, malformed, newer than this release, or one no upgrader reads.</exception>
    public static JsonObject Upgrade(JsonObject document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var version = Version(document);
        var current = document;
        for (var guard = 0; version != CanvasDocument.CurrentSchemaVersion; guard++)
        {
            if (!_steps.TryGetValue(version, out var step) || guard > _steps.Count)
            {
                throw new CanvasFormatException(
                    $"The canvas has the schema version {version}, which this release cannot read. It reads {string.Join(", ", SupportedVersions)}.");
            }

            current = step.Upgrade(current);
            current["schemaVersion"] = step.To;
            version = step.To;
        }

        return current;
    }

    private static string Version(JsonObject document)
    {
        if (document["schemaVersion"] is not JsonValue value || !value.TryGetValue<string>(out var version))
        {
            throw new CanvasFormatException("The canvas has no schema version.");
        }

        var parts = version.Split('.');
        return parts.Length == 2 && parts.All(part => part.Length > 0 && int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            ? version
            : throw new CanvasFormatException($"The schema version '{version}' is not major.minor.");
    }
}
