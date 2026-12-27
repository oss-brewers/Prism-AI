using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Prism.Studio.Canvas;

/// <summary>Why a document cannot be read.</summary>
/// <param name="Code"><c>CNV-101</c>: it is not JSON, not an object, or breaks the schema of 2.0; <c>CNV-102</c>: its <c>schemaVersion</c>
/// is missing or one this library does not read.</param>
/// <param name="Pointer">Where, as a JSON Pointer into the document as sent; empty for the document itself.</param>
/// <param name="Message">What a person reads.</param>
public sealed record CanvasReadProblem(string Code, string Pointer, string Message);

/// <summary>What reading a document gave: the document and the JSON it was read from, or the reason it is unreadable.</summary>
public sealed record CanvasReading
{
    /// <summary>The document, when it was read.</summary>
    public CanvasDocument? Document { get; init; }

    /// <summary>The JSON object the document was read from, as sent; null when the text was not a JSON object.</summary>
    public JsonObject? Json { get; init; }

    /// <summary>The upgrade that brought a document of an earlier schema to the current one; null for a document of the current schema.
    /// Its <see cref="UpgradeResult.FromVersion"/> is the version the document was stored in (<c>upgradedFrom</c>).</summary>
    public UpgradeResult? Upgrade { get; init; }

    /// <summary>Why it is unreadable, when it is.</summary>
    public CanvasReadProblem? Problem { get; init; }

    /// <summary>Every place the document breaks the schema, when that is why it is unreadable; the first of them is <see cref="Problem"/>.</summary>
    public IReadOnlyList<SchemaFault> Faults { get; init; } = [];

    /// <summary>True when <see cref="Document"/> is set.</summary>
    [MemberNotNullWhen(true, nameof(Document), nameof(Json))]
    [MemberNotNullWhen(false, nameof(Problem))]
    public bool IsReadable => Document is not null;
}

/// <summary>Reads a design's document (T5.1). It never throws: what cannot be read is answered with its reason. A property this release
/// does not know is kept, at every level, and written back by <see cref="CanvasWriter"/>. A document of schema 1.0 is upgraded first
/// (T5.2), and the reading carries the upgrade.</summary>
public static class CanvasReader
{
    /// <summary>The schema versions this library reads.</summary>
    public static IReadOnlyList<string> Versions { get; } = [.. CanvasUpgrade.From, CanvasDocument.CurrentSchemaVersion];

    /// <summary>Reads a document from its JSON text.</summary>
    /// <param name="json">The text.</param>
    /// <param name="context">What an upgrade of a 1.0 context layer needs; see <see cref="UpgradeContext"/>.</param>
    public static CanvasReading Read(string? json, UpgradeContext? context = null)
    {
        if (json is null)
        {
            return Unreadable(null, "CNV-101", string.Empty, "There is no document.");
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { MaxDepth = MaxDepth });
        }
        catch (JsonException exception)
        {
            return Unreadable(null, "CNV-101", string.Empty, $"The document is not JSON: {exception.Message}");
        }

        return Read(node, context);
    }

    /// <summary>Reads a document from JSON already parsed. The node is not changed; a 1.0 document is upgraded in a copy.</summary>
    /// <param name="json">The JSON.</param>
    /// <param name="context">What an upgrade of a 1.0 context layer needs; see <see cref="UpgradeContext"/>.</param>
    public static CanvasReading Read(JsonNode? json, UpgradeContext? context = null) => Read(json, context, upgrade: true);

    /// <summary>Reads a document of the current schema only, as validation reads one: another version is <c>CNV-102</c>, not upgraded.</summary>
    internal static CanvasReading ReadCurrent(JsonNode? json) => Read(json, null, upgrade: false);

    private static CanvasReading Read(JsonNode? json, UpgradeContext? context, bool upgrade)
    {
        if (json is not JsonObject document)
        {
            return Unreadable(null, "CNV-101", string.Empty, "A document is a JSON object.");
        }

        if (document["schemaVersion"] is not JsonValue versionValue || !versionValue.TryGetValue<string>(out var version))
        {
            return Unreadable(document, "CNV-102", "/schemaVersion", "The document has no schema version.");
        }

        if (!Versions.Contains(version, StringComparer.Ordinal) || (!upgrade && version != CanvasDocument.CurrentSchemaVersion))
        {
            return Unreadable(document, "CNV-102", "/schemaVersion",
                string.Format(CultureInfo.InvariantCulture, "The schema version {0} is not one this release reads; it reads {1}.", version, upgrade ? string.Join(", ", Versions) : CanvasDocument.CurrentSchemaVersion));
        }

        if (version != CanvasDocument.CurrentSchemaVersion)
        {
            var upgraded = CanvasUpgrade.ToCurrent(document, context);
            if (upgraded.Problem is not null)
            {
                return Unreadable(document, upgraded.Problem.Code, upgraded.Problem.Pointer, upgraded.Problem.Message);
            }

            return Read(upgraded.Document!, context) with { Upgrade = upgraded };
        }

        JsonElement element;
        try
        {
            element = JsonSerializer.SerializeToElement(document, CanvasJsonOptions.Default);
        }
        catch (Exception exception) when (exception is JsonException or InvalidOperationException)
        {
            return Unreadable(document, "CNV-101", string.Empty, $"The document cannot be read: {exception.Message}");
        }

        var faults = CanvasSchema.CheckDocument(element);
        if (faults.Count > 0)
        {
            return Unreadable(document, "CNV-101", faults[0].Pointer, faults[0].Message) with { Faults = faults };
        }

        try
        {
            var read = element.Deserialize<CanvasDocument>(CanvasJsonOptions.Default);
            return read is null
                ? Unreadable(document, "CNV-101", string.Empty, "A document is a JSON object.")
                : new CanvasReading { Document = read, Json = document };
        }
        catch (Exception exception) when (exception is JsonException or NotSupportedException or InvalidOperationException or FormatException)
        {
            var pointer = exception is JsonException { Path: { } path } ? CanvasSchema.Pointer(path) : string.Empty;
            return Unreadable(document, "CNV-101", pointer, $"The document cannot be read: {exception.Message}");
        }
    }

    // Deeper than nesting 6 of nodes (CNV-104) with their configuration, and shallow enough that no reader recurses without bound.
    private const int MaxDepth = 256;

    private static CanvasReading Unreadable(JsonObject? json, string code, string pointer, string message) =>
        new() { Json = json, Problem = new CanvasReadProblem(code, pointer, message) };
}

/// <summary>The serializer options of a document: names as written, members the model does not know kept, nulls not written.</summary>
internal static class CanvasJsonOptions
{
    public static JsonSerializerOptions Default { get; } = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        MaxDepth = 256,
    };
}
