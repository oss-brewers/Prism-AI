using System.Net;
using System.Text;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using UtfUnknown;

namespace PrismRag.Plugins.Parsing.Text;

/// <summary>
/// Turns the bytes of a text file into a string: a byte order mark decides first, then valid UTF-8 is UTF-8, and
/// anything else is detected by its byte statistics, Windows-1252 when nothing is told.
/// </summary>
public static class TextDecoder
{
    static TextDecoder() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>The text of the bytes, and the encoding it was read in.</summary>
    public static (string Text, Encoding Encoding) Decode(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF]))
        {
            return (Encoding.UTF8.GetString(bytes[3..]), Encoding.UTF8);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE]))
        {
            return (Encoding.Unicode.GetString(bytes[2..]), Encoding.Unicode);
        }

        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF]))
        {
            return (Encoding.BigEndianUnicode.GetString(bytes[2..]), Encoding.BigEndianUnicode);
        }

        if (System.Text.Unicode.Utf8.IsValid(bytes))
        {
            return (Encoding.UTF8.GetString(bytes), Encoding.UTF8);
        }

        var detected = CharsetDetector.DetectFromBytes(bytes.ToArray()).Detected?.Encoding ?? Encoding.GetEncoding(1252);
        return (detected.GetString(bytes), detected);
    }
}

/// <summary>What the text parsers share: reading the file, reporting progress, and building the document.</summary>
public abstract class TextParserBase : IDocumentParser
{
    /// <summary>The largest file a text parser reads whole.</summary>
    public const long MaximumBytes = 256L * 1024 * 1024;

    /// <inheritdoc />
    public abstract ParserDescriptor Descriptor { get; }

    /// <inheritdoc />
    public virtual bool CanParse(SourceFileInfo file, ParserOptions options)
    {
        ArgumentNullException.ThrowIfNull(file);
        return Descriptor.Formats.Contains(file.Extension, StringComparer.OrdinalIgnoreCase) && file.Length <= MaximumBytes;
    }

    /// <inheritdoc />
    public async Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        cancellationToken.ThrowIfCancellationRequested();
        using var buffer = new MemoryStream();
        await request.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        if (buffer.Length > MaximumBytes)
        {
            throw new PermanentPortException($"The file has {buffer.Length} bytes; a text parser reads at most {MaximumBytes}.");
        }

        progress.Report(new StageProgress(Stage, 0.1, "Read"));
        var (text, _) = TextDecoder.Decode(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
        cancellationToken.ThrowIfCancellationRequested();
        var builder = new DocumentBuilder();
        var info = Parse(text.ReplaceLineEndings("\n"), request, builder, cancellationToken);
        progress.Report(new StageProgress(Stage, 1, "Parsed"));
        return new ParsedDocument
        {
            Info = info with { SourceFormat = request.File.Extension, ParserId = Descriptor.Id, ParserVersion = Descriptor.Version },
            Blocks = builder.Blocks,
        };
    }

    /// <summary>The stage progress is reported under.</summary>
    protected const string Stage = "parse";

    /// <summary>Parses the text into blocks and returns what is known about the document.</summary>
    protected abstract DocumentInfo Parse(string text, ParseRequest request, DocumentBuilder builder, CancellationToken cancellationToken);

    /// <summary>The information of a document of which nothing more is known.</summary>
    protected DocumentInfo EmptyInfo => new() { SourceFormat = string.Empty, ParserId = Descriptor.Id };
}

/// <summary>Collects blocks in reading order, numbering them as they come.</summary>
public sealed class DocumentBuilder
{
    private readonly List<Block> _blocks = [];

    /// <summary>The blocks so far.</summary>
    public IReadOnlyList<Block> Blocks => _blocks;

    /// <summary>The order the next block gets.</summary>
    public int Next => _blocks.Count;

    /// <summary>Adds a block, giving it the next order.</summary>
    public void Add(Func<int, Block> block)
    {
        ArgumentNullException.ThrowIfNull(block);
        _blocks.Add(block(_blocks.Count));
    }

    /// <summary>A heading.</summary>
    public void Heading(int level, string text) => Add(order => new HeadingBlock(level, text) { Order = order });

    /// <summary>A paragraph, unless the text is blank.</summary>
    public void Paragraph(string text)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            Add(order => new ParagraphBlock(text.Trim()) { Order = order });
        }
    }

    /// <summary>A table from rows of cells, the first row its header when told so.</summary>
    public void Table(IReadOnlyList<IReadOnlyList<string>> rows, bool firstRowIsHeader)
    {
        ArgumentNullException.ThrowIfNull(rows);
        var cells = new List<TableCell>();
        var html = new StringBuilder("<table>");
        for (var row = 0; row < rows.Count; row++)
        {
            var header = firstRowIsHeader && row == 0;
            html.Append("<tr>");
            for (var column = 0; column < rows[row].Count; column++)
            {
                var text = rows[row][column];
                cells.Add(new TableCell(row, column, text, IsHeader: header));
                html.Append(header ? "<th>" : "<td>").Append(WebUtility.HtmlEncode(text)).Append(header ? "</th>" : "</td>");
            }

            html.Append("</tr>");
        }

        html.Append("</table>");
        Add(order => new TableBlock(html.ToString(), cells) { Order = order });
    }
}
