using System.Diagnostics.CodeAnalysis;
using System.Text.Json;
using System.Text.Json.Serialization;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Storage;

namespace PrismRag.Abstractions.Documents;

/// <summary>A rectangle on a page, in page points with the origin at the top left.</summary>
/// <param name="Left">The left edge.</param>
/// <param name="Top">The top edge.</param>
/// <param name="Right">The right edge.</param>
/// <param name="Bottom">The bottom edge.</param>
public readonly record struct BoundingBox(double Left, double Top, double Right, double Bottom)
{
    /// <summary>The width.</summary>
    [JsonIgnore]
    public double Width => Right - Left;

    /// <summary>The height.</summary>
    [JsonIgnore]
    public double Height => Bottom - Top;
}

/// <summary>Where something is in a paged document.</summary>
/// <param name="PageIndex">The page, counted from zero.</param>
/// <param name="Box">The rectangle on that page.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record Position(int PageIndex, BoundingBox Box);

/// <summary>What is known about a document as a whole.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record DocumentInfo
{
    /// <summary>The format the document came in, as a lower-case file extension without the dot.</summary>
    public required string SourceFormat { get; init; }

    /// <summary>The id of the parser that read it.</summary>
    public required string ParserId { get; init; }

    /// <summary>The version of that parser.</summary>
    public string? ParserVersion { get; init; }

    /// <summary>The title.</summary>
    public string? Title { get; init; }

    /// <summary>The author.</summary>
    public string? Author { get; init; }

    /// <summary>The main language.</summary>
    public string? Language { get; init; }

    /// <summary>The number of pages, for a paged format.</summary>
    public int? PageCount { get; init; }
}

/// <summary>One cell of a table.</summary>
/// <param name="Row">The row, counted from zero.</param>
/// <param name="Column">The column, counted from zero.</param>
/// <param name="Text">The text of the cell.</param>
/// <param name="RowSpan">How many rows it covers.</param>
/// <param name="ColumnSpan">How many columns it covers.</param>
/// <param name="IsHeader">True for a header cell.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record TableCell(int Row, int Column, string Text, int RowSpan = 1, int ColumnSpan = 1, bool IsHeader = false)
{
    /// <summary>
    /// Where the cell is, in page points, when the table's structure was recognised from an image; a parser places the
    /// page's words in cells by it (design document 05, section 6.2, step 6). Null for a table read from its format.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public BoundingBox? Box { get; init; }
}

/// <summary>
/// One piece of a parsed document. Blocks are in reading order. In JSON a block carries a <c>type</c>
/// property that says which kind it is.
/// </summary>
[JsonPolymorphic(TypeDiscriminatorPropertyName = "type")]
[JsonDerivedType(typeof(HeadingBlock), "heading")]
[JsonDerivedType(typeof(ParagraphBlock), "paragraph")]
[JsonDerivedType(typeof(ListItemBlock), "listItem")]
[JsonDerivedType(typeof(TableBlock), "table")]
[JsonDerivedType(typeof(FigureBlock), "figure")]
[JsonDerivedType(typeof(FormulaBlock), "formula")]
[JsonDerivedType(typeof(CodeBlock), "code")]
[JsonDerivedType(typeof(HeaderFooterBlock), "headerFooter")]
[JsonDerivedType(typeof(MediaSegmentBlock), "mediaSegment")]
[JsonDerivedType(typeof(RecordBlock), "record")]
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public abstract record Block
{
    private protected Block()
    {
    }

    /// <summary>The place of the block in reading order.</summary>
    public required int Order { get; init; }

    /// <summary>Where the block is, or null for a format without pages.</summary>
    public Position? Position { get; init; }

    /// <summary>The language of the block, when it differs from that of the document.</summary>
    public string? Language { get; init; }
}

/// <summary>A heading.</summary>
/// <param name="Level">The level, where 1 is the highest.</param>
/// <param name="Text">The text.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record HeadingBlock(int Level, string Text) : Block;

/// <summary>A paragraph.</summary>
/// <param name="Text">The text.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ParagraphBlock(string Text) : Block;

/// <summary>An item of a list.</summary>
/// <param name="Depth">How deeply it is nested, where 0 is the outermost list.</param>
/// <param name="Ordered">True for a numbered list.</param>
/// <param name="Text">The text.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ListItemBlock(int Depth, bool Ordered, string Text) : Block;

/// <summary>A table.</summary>
/// <param name="Html">The table as HTML, which keeps merged cells.</param>
/// <param name="Cells">The cells.</param>
/// <param name="Caption">The caption.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record TableBlock(string Html, IReadOnlyList<TableCell> Cells, string? Caption = null) : Block
{
    /// <summary>A description a vision model wrote, when vision enhancement covers tables; left out of the JSON when there is none.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Description { get; init; }
}

/// <summary>A figure.</summary>
/// <param name="ImageId">The id of the image among the images of the document.</param>
/// <param name="Caption">The caption.</param>
/// <param name="Description">A description a vision model wrote.</param>
/// <param name="OcrText">Text recognised in the image.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record FigureBlock(string ImageId, string? Caption = null, string? Description = null, string? OcrText = null) : Block;

/// <summary>A formula.</summary>
/// <param name="Latex">The formula in LaTeX.</param>
/// <param name="Text">The formula as plain text, when the parser produced one.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record FormulaBlock(string Latex, string? Text = null) : Block;

/// <summary>A piece of source code.</summary>
/// <param name="CodeLanguage">The programming language, or an empty string when it is not known.</param>
/// <param name="Text">The code.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record CodeBlock(string CodeLanguage, string Text) : Block;

/// <summary>A running header or footer. Parsers drop these unless told to keep them.</summary>
/// <param name="IsHeader">True for a header, false for a footer.</param>
/// <param name="Text">The text.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record HeaderFooterBlock(bool IsHeader, string Text) : Block;

/// <summary>A stretch of an audio or video recording.</summary>
/// <param name="Start">Where it starts.</param>
/// <param name="End">Where it ends.</param>
/// <param name="Speaker">Who speaks, when that is known.</param>
/// <param name="Text">What is said.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record MediaSegmentBlock(TimeSpan Start, TimeSpan End, string? Speaker, string Text) : Block;

/// <summary>One row of a spreadsheet or one object of a JSON file.</summary>
/// <param name="Fields">The values by column name.</param>
/// <param name="RowIndex">The row, counted from zero.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record RecordBlock(IReadOnlyDictionary<string, string?> Fields, int RowIndex) : Block;

/// <summary>An entry of the outline of a document.</summary>
/// <param name="Level">The level, where 1 is the highest.</param>
/// <param name="Title">The title.</param>
/// <param name="PageIndex">The page it points to, counted from zero.</param>
/// <param name="BlockOrder">The block it points to.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record OutlineEntry(int Level, string Title, int? PageIndex = null, int? BlockOrder = null);

/// <summary>An image taken out of a document and kept in the blob store.</summary>
/// <param name="Id">The id blocks refer to it by.</param>
/// <param name="Key">Where it is stored.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="Width">Its width in pixels.</param>
/// <param name="Height">Its height in pixels.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ImageAsset(string Id, BlobKey Key, string MediaType, int Width, int Height);

/// <summary>How far a stage has come.</summary>
/// <param name="Stage">The stage.</param>
/// <param name="Fraction">The share that is done, from 0 to 1.</param>
/// <param name="Message">What it is doing, for the user.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record StageProgress(string Stage, double Fraction, string? Message = null);

/// <summary>Something a stage could not do fully without failing.</summary>
/// <param name="Code">A stable code, for example <c>parse.page-skipped</c>.</param>
/// <param name="Message">What happened, for the user.</param>
/// <param name="PageIndex">The page it concerns, counted from zero.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record StageWarning(string Code, string Message, int? PageIndex = null);

/// <summary>
/// The structured form of a document. Every parser returns it, every chunker consumes it, and the parsed
/// view shows it.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ParsedDocument
{
    /// <summary>The version of the JSON form this host writes.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>The version of the JSON form the document was written in.</summary>
    [JsonPropertyOrder(-1)]
    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>What is known about the document as a whole.</summary>
    public required DocumentInfo Info { get; init; }

    /// <summary>The blocks, in reading order.</summary>
    public required IReadOnlyList<Block> Blocks { get; init; }

    /// <summary>The outline, when the document has one.</summary>
    public IReadOnlyList<OutlineEntry> Outline { get; init; } = [];

    /// <summary>The images that were taken out.</summary>
    public IReadOnlyList<ImageAsset> Images { get; init; } = [];

    /// <summary>What the parser could not do fully.</summary>
    public IReadOnlyList<StageWarning> Warnings { get; init; } = [];
}

/// <summary>Writes a <see cref="ParsedDocument"/> as JSON and reads it back.</summary>
public static class ParsedDocumentSerializer
{
    /// <summary>The document as JSON text.</summary>
    public static string Serialize(ParsedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonSerializer.Serialize(document, AbstractionsJsonContext.Default.ParsedDocument);
    }

    /// <summary>The document as UTF-8 JSON.</summary>
    public static byte[] SerializeToUtf8Bytes(ParsedDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonSerializer.SerializeToUtf8Bytes(document, AbstractionsJsonContext.Default.ParsedDocument);
    }

    /// <summary>Reads a document from JSON text.</summary>
    /// <exception cref="JsonException">The text is not a parsed document this host can read. The message says why.</exception>
    public static ParsedDocument Deserialize(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        return Check(Read(() => JsonSerializer.Deserialize(json, AbstractionsJsonContext.Default.ParsedDocument)));
    }

    /// <summary>Reads a document from UTF-8 JSON.</summary>
    /// <exception cref="JsonException">The bytes are not a parsed document this host can read. The message says why.</exception>
    public static ParsedDocument Deserialize(ReadOnlyMemory<byte> utf8Json) =>
        Check(Read(() => JsonSerializer.Deserialize(utf8Json.Span, AbstractionsJsonContext.Default.ParsedDocument)));

    private static ParsedDocument? Read(Func<ParsedDocument?> read)
    {
        try
        {
            return read();
        }
        catch (NotSupportedException exception)
        {
            throw new JsonException("The parsed document holds a block without a 'type', or with one this host does not know.", exception);
        }
        catch (JsonException exception)
        {
            throw new JsonException($"The parsed document could not be read: {exception.Message}", exception);
        }
    }

    private static ParsedDocument Check(ParsedDocument? document)
    {
        if (document is null)
        {
            throw new JsonException("The parsed document is empty.");
        }

        return document.SchemaVersion is >= 1 and <= ParsedDocument.CurrentSchemaVersion
            ? document
            : throw new JsonException(
                $"The parsed document has schema version {document.SchemaVersion}; this host reads versions 1 to {ParsedDocument.CurrentSchemaVersion}.");
    }
}
