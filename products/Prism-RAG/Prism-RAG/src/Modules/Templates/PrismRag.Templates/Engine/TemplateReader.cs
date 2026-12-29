using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Templates.Contracts;

namespace PrismRag.Templates.Engine;

/// <summary>The format a template's text is written in.</summary>
internal enum TemplateFormat
{
    /// <summary>Decided from the text: JSON when it starts with an opening brace, YAML otherwise.</summary>
    Auto = 0,

    /// <summary>JSON.</summary>
    Json = 1,

    /// <summary>YAML.</summary>
    Yaml = 2,
}

/// <summary>Reads a template from JSON or YAML (L04, section 1; C4.1).</summary>
internal static class TemplateReader
{
    /// <summary>The largest template, in bytes of its text (TPL-103).</summary>
    public const int MaxBytes = 256 * 1024;

    /// <summary>The deepest a template nests (TPL-103).</summary>
    public const int MaxDepth = 12;

    private static readonly JsonDocumentOptions _json = new() { MaxDepth = MaxDepth + 1, CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = false };

    /// <summary>Reads a template.</summary>
    /// <param name="text">The text.</param>
    /// <param name="format">Its format, or <see cref="TemplateFormat.Auto"/>.</param>
    /// <exception cref="FormatException">The text is not a JSON or YAML object, is too large or nests too deeply.</exception>
    public static TemplateDocument Read(string text, TemplateFormat format = TemplateFormat.Auto)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (System.Text.Encoding.UTF8.GetByteCount(text) > MaxBytes)
        {
            throw new FormatException($"A template is at most {MaxBytes / 1024} KB (TPL-103).");
        }

        var json = format == TemplateFormat.Json || (format == TemplateFormat.Auto && text.TrimStart().StartsWith('{', StringComparison.Ordinal));
        JsonNode? root;
        try
        {
            root = json ? JsonNode.Parse(text, documentOptions: _json) : TemplateYaml.Read(text);
        }
        catch (JsonException exception)
        {
            throw new FormatException($"The template is not valid JSON: {exception.Message}", exception);
        }

        if (root is not JsonObject obj)
        {
            throw new FormatException("A template is an object.");
        }

        if (Depth(obj) > MaxDepth)
        {
            throw new FormatException($"A template nests at most {MaxDepth} deep (TPL-103).");
        }

        return new TemplateDocument(obj);
    }

    /// <summary>How deeply a node nests: a value is 0, an object or list one more than its deepest member.</summary>
    /// <param name="node">The node.</param>
    public static int Depth(JsonNode? node) => node switch
    {
        JsonObject obj => 1 + obj.Select(pair => Depth(pair.Value)).DefaultIfEmpty(0).Max(),
        JsonArray array => 1 + array.Select(Depth).DefaultIfEmpty(0).Max(),
        _ => 0,
    };
}
