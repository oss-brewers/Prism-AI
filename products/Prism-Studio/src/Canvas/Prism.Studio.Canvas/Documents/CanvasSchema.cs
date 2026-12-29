using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Prism.Studio.Plans;

namespace Prism.Studio.Canvas;

/// <summary>A place in a document that breaks a schema, and why.</summary>
/// <param name="Pointer">The place, as a JSON Pointer into the document as sent (RFC 6901); empty for the document itself.</param>
/// <param name="Message">What a person reads.</param>
public sealed record SchemaFault(string Pointer, string Message);

/// <summary>The JSON Schemas of document 2.0, embedded: one for the document and one for each kind's <c>settings</c> (T5.1; L01, section
/// 2.1). The document's schema holds its structure only; unique ids, patterns, secrets and sizes are the validator's rules
/// <c>CNV-103</c> to <c>CNV-106</c>, so that each problem has one code.</summary>
public static partial class CanvasSchema
{
    private static readonly Lazy<JsonElement> DocumentSchema = new(() => Load("canvas-2.0"));

    private static readonly Lazy<IReadOnlyDictionary<CanvasKind, JsonElement>> SettingsSchemas = new(() =>
        Enum.GetValues<CanvasKind>().ToDictionary(kind => kind, kind => Load("settings-" + Name(kind))));

    /// <summary>The schema of a document of version 2.0.</summary>
    public static JsonElement Document => DocumentSchema.Value;

    /// <summary>The schema of a kind's <c>settings</c>.</summary>
    public static JsonElement SettingsOf(CanvasKind kind) =>
        SettingsSchemas.Value.TryGetValue(kind, out var schema) ? schema : throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a kind of design.");

    /// <summary>The places where a document breaks the schema of 2.0 (<c>CNV-101</c>); empty when it holds.</summary>
    public static IReadOnlyList<SchemaFault> CheckDocument(JsonElement document) => Faults(Document, document, prefix: string.Empty);

    /// <summary>The places where a document's <c>settings</c> break its kind's schema (<c>CNV-107</c>), as pointers into the document.</summary>
    public static IReadOnlyList<SchemaFault> CheckSettings(CanvasKind kind, JsonElement settings) => Faults(SettingsOf(kind), settings, prefix: "/settings");

    /// <summary>The kind's name in a document: <c>agent</c>, <c>team</c>, <c>flow</c> or <c>context</c>.</summary>
    public static string Name(CanvasKind kind) => kind switch
    {
        CanvasKind.Agent => "agent",
        CanvasKind.Team => "team",
        CanvasKind.Flow => "flow",
        CanvasKind.Context => "context",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a kind of design."),
    };

    /// <summary>The JSON Pointer of a path as the schema validator and <see cref="JsonException.Path"/> write it: <c>$.nodes[0].id</c> is
    /// <c>/nodes/0/id</c>.</summary>
    internal static string Pointer(string? path, string prefix = "")
    {
        var builder = new StringBuilder(prefix);
        if (string.IsNullOrEmpty(path) || path == "$")
        {
            return builder.ToString();
        }

        foreach (Match segment in PathSegment().Matches(path))
        {
            var name = segment.Groups["index"].Success ? segment.Groups["index"].Value
                : segment.Groups["quoted"].Success ? segment.Groups["quoted"].Value
                : segment.Groups["name"].Value;
            builder.Append('/').Append(name.Replace("~", "~0", StringComparison.Ordinal).Replace("/", "~1", StringComparison.Ordinal));
        }

        return builder.ToString();
    }

    private static List<SchemaFault> Faults(JsonElement schema, JsonElement value, string prefix) =>
        [.. PlanSchema.Validate(schema, value).Select(error => new SchemaFault(Pointer(error.Path, prefix), error.Message))];

    private static JsonElement Load(string name)
    {
        var resource = $"Prism.Studio.Canvas.Schemas.{name}.schema.json";
        using var stream = typeof(CanvasSchema).Assembly.GetManifestResourceStream(resource)
                           ?? throw new InvalidOperationException($"The schema '{resource}' is not embedded.");
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.Clone();
    }

    // "$" then ".name", "['quoted']" or "[index]", as PlanSchema and System.Text.Json write a path.
    [GeneratedRegex(@"\.(?<name>[^.\[]+)|\['(?<quoted>(?:[^']|'')*)'\]|\[(?<index>\d+)\]", RegexOptions.CultureInvariant, matchTimeoutMilliseconds: 1000)]
    private static partial Regex PathSegment();
}
