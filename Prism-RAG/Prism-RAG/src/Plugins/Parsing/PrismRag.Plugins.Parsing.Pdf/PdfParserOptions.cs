using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Plugins.Parsing.Pdf;

/// <summary>How a PDF is read, from the parser settings of a dataset or document.</summary>
/// <param name="Mode">The mode: <c>text</c>; the layout-aware mode comes in Phase 5.</param>
/// <param name="Pages">The pages to read.</param>
/// <param name="OutlineAsHeadings">True to take the headings and their levels from the outline when the file has one.</param>
public sealed record PdfParserOptions(string Mode, PdfPageRange Pages, bool OutlineAsHeadings)
{
    /// <summary>The plain-text mode.</summary>
    public const string TextMode = "text";

    /// <summary>The schema of the settings.</summary>
    public static JsonSchemaDocument Schema { get; } = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "mode":{"type":"string","enum":["text","layout"],"default":"text"},
          "pageRanges":{"type":"string","description":"Pages to read, counted from 1, for example 1-5,8,10-"},
          "outlineAsHeadings":{"type":"boolean","default":true}
        },"additionalProperties":false}
        """);

    /// <summary>The options when nothing is set.</summary>
    public static PdfParserOptions Default { get; } = new(TextMode, PdfPageRange.All, OutlineAsHeadings: true);

    /// <summary>Reads the settings.</summary>
    /// <exception cref="PermanentPortException">A page range is not valid.</exception>
    public static PdfParserOptions From(JsonElement? settings)
    {
        if (settings is not { ValueKind: JsonValueKind.Object } given)
        {
            return Default;
        }

        var mode = given.TryGetProperty("mode", out var modeValue) && modeValue.ValueKind == JsonValueKind.String ? modeValue.GetString()! : TextMode;
        var pages = PdfPageRange.All;
        if (given.TryGetProperty("pageRanges", out var rangesValue) && rangesValue.ValueKind == JsonValueKind.String)
        {
            pages = PdfPageRange.TryParse(rangesValue.GetString()!, out var parsed, out var error)
                ? parsed
                : throw new PermanentPortException($"The page ranges are not valid: {error}");
        }

        var outline = !given.TryGetProperty("outlineAsHeadings", out var outlineValue) || outlineValue.ValueKind != JsonValueKind.False;
        return new PdfParserOptions(mode, pages, outline);
    }
}
