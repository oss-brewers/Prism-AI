using System.Text.Json;
using PrismRag.Abstractions.Errors;

namespace PrismRag.Plugins.Parsing.Pdf.Layout;

/// <summary>
/// The thresholds of the layout-aware pipeline (design document 05, section 6.2), with the defaults of the design and the
/// four values WP-0.9 added (sections 7.3 and 7.6 of its report). A dataset or document may set the ones its schema names
/// in its parser settings; each is checked against its range.
/// </summary>
internal sealed record PdfLayoutOptions
{
    /// <summary>The resolution pages are rendered at (step 2), from 150 to 300.</summary>
    public int Dpi { get; init; } = 200;

    /// <summary>The longest side of a rendered page, in pixels (step 2).</summary>
    public int MaximumSide { get; init; } = 4000;

    /// <summary>A page is digital when embedded words cover this share of its text regions (step 1).</summary>
    public double DigitalCoverage { get; init; } = 0.7;

    /// <summary>A line belongs to the region that holds this share of it (step 5).</summary>
    public double LineInRegion { get; init; } = 0.5;

    /// <summary>A word level with a region and this many line heights from its side belongs to it (finding 6 of WP-0.9).</summary>
    public double WordSnap { get; init; } = 1.5;

    /// <summary>A figure whose text lines cover this share of it is not a figure (finding 12).</summary>
    public double FigureTextShare { get; init; } = 0.25;

    /// <summary>Order columns by the rules of finding 4; false orders top to bottom, left to right (step 7).</summary>
    public bool MultiColumn { get; init; } = true;

    /// <summary>Lines merge into one paragraph while the gap between them is at most this many line heights (step 8).</summary>
    public double ParagraphGap { get; init; } = 1.5;

    /// <summary>A line indented by more than this many font sizes starts a paragraph (step 8).</summary>
    public double Indent { get; init; } = 0.8;

    /// <summary>A font size that differs by more than this share starts a paragraph (step 8).</summary>
    public double FontSizeChange { get; init; } = 0.15;

    /// <summary>A caption joins the nearest figure or table within this many caption heights (step 9).</summary>
    public double CaptionDistance { get; init; } = 1.5;

    /// <summary>Text recurring at the same place on this share of pages is a running header or footer (step 11).</summary>
    public double RecurrenceShare { get; init; } = 0.5;

    /// <summary>A leading page with this share of contents lines is a table of contents (step 12).</summary>
    public double ContentsShare { get; init; } = 0.6;

    /// <summary>Remove running headers and footers (step 11).</summary>
    public bool RemoveHeadersAndFooters { get; init; } = true;

    /// <summary>Remove leading contents pages (step 12).</summary>
    public bool RemoveContents { get; init; } = true;

    /// <summary>The language to read scanned pages in, when the request names none.</summary>
    public string? Language { get; init; }

    /// <summary>The schema of the settings the layout mode adds to those of the PDF parser.</summary>
    public const string SchemaProperties = """
        "dpi":{"type":"integer","minimum":150,"maximum":300,"default":200},
        "multiColumn":{"type":"boolean","default":true},
        "removeContents":{"type":"boolean","default":true}
        """;

    /// <summary>The options of a parse: the defaults with what the settings and the request give.</summary>
    /// <exception cref="PermanentPortException">A setting is out of its range.</exception>
    public static PdfLayoutOptions From(JsonElement? settings, bool removeHeadersAndFooters, string? language)
    {
        var options = new PdfLayoutOptions { RemoveHeadersAndFooters = removeHeadersAndFooters, Language = language };
        if (settings is not { ValueKind: JsonValueKind.Object } given)
        {
            return options;
        }

        if (given.TryGetProperty("dpi", out var dpi) && dpi.ValueKind == JsonValueKind.Number)
        {
            options = options with { Dpi = dpi.TryGetInt32(out var value) && value is >= 150 and <= 300 ? value : throw new PermanentPortException("The setting 'dpi' is from 150 to 300.") };
        }

        if (given.TryGetProperty("multiColumn", out var columns) && columns.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            options = options with { MultiColumn = columns.GetBoolean() };
        }

        if (given.TryGetProperty("removeContents", out var contents) && contents.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            options = options with { RemoveContents = contents.GetBoolean() };
        }

        return options;
    }
}
