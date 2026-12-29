using System.Globalization;
using System.Text.Json;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Plugins.Parsing.Office.Legacy;
using PrismRag.Plugins.Parsing.Text;

namespace PrismRag.Plugins.Parsing.Office;

/// <summary>
/// The Office 97–2003 formats (design document 05, section 7): Word (.doc) as its paragraphs, tables and footnotes, Excel
/// (.xls) as the XLSX parser reads a workbook (a table or records per sheet), PowerPoint (.ppt) as one section per slide
/// with its title, text and notes. The files are read from their compound files; a file the readers cannot read (Word 6,
/// a damaged file) goes to the office converter when the deployment has one, and is then read as its OpenXML form; without
/// one it fails with guidance. A file protected by a password always fails. It runs in the parser host, because the legacy
/// formats are where damaged and hostile files are most often found.
/// </summary>
/// <param name="blobs">Where the images of converted files go.</param>
/// <param name="converters">The office converter of the deployment, if it has one.</param>
public sealed class LegacyOfficeParser(IBlobStore blobs, IEnumerable<IOfficeConverter> converters) : IDocumentParser
{
    /// <summary>The largest file the parser reads.</summary>
    public const long MaximumBytes = 256L * 1024 * 1024;

    /// <summary>The code of the warning for a file read through the converter.</summary>
    public const string Converted = "parse.converted";

    private const string Stage = "parse";

    private readonly IOfficeConverter? _converter = converters.FirstOrDefault();

    /// <inheritdoc />
    public ParserDescriptor Descriptor { get; } = new()
    {
        Id = "office.legacy",
        DisplayName = "Office 97–2003 (DOC, XLS, PPT)",
        Version = "1.0",
        Formats = ["doc", "xls", "ppt"],
        Isolation = IsolationMode.ParserHost,
        OptionsSchema = JsonSchemaDocument.Parse("""{"type":"object","properties":{"mode":{"type":"string","enum":["table","records"],"default":"table"},"notes":{"type":"boolean","default":true}},"additionalProperties":false}"""),
    };

    /// <inheritdoc />
    public bool CanParse(SourceFileInfo file, ParserOptions options)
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
        byte[] bytes;
        using (var buffer = new MemoryStream())
        {
            await request.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            bytes = buffer.ToArray();
        }

        progress.Report(new StageProgress(Stage, 0.1, "Read"));
        var format = string.Concat(request.File.Extension.Select(char.ToLowerInvariant));
        var builder = new DocumentBuilder();
        int? pages = null;
        try
        {
            using var content = new MemoryStream(bytes, writable: false);
            switch (format)
            {
                case "doc":
                    Word(WordBinaryReader.Read(content), builder);
                    break;
                case "xls":
                    ExcelBinaryReader.Read(content, Records(request.Options), builder, cancellationToken);
                    break;
                case "ppt":
                    var slides = PowerPointBinaryReader.Read(content);
                    PowerPoint(slides, Notes(request.Options), builder);
                    pages = slides.Count;
                    break;
                default:
                    throw new PermanentPortException($"The legacy parser does not read .{format} files.");
            }
        }
        catch (LegacyFormatException exception) when (!exception.IsEncrypted && _converter is not null)
        {
            return await ConvertAsync(bytes, format, exception, request, progress, cancellationToken).ConfigureAwait(false);
        }
        catch (LegacyFormatException exception)
        {
            var guidance = exception.IsEncrypted
                ? string.Empty
                : $" Save it as .{OpenXmlFormat(format)} and upload it again, or configure the office converter (Prism:Rag:Plugins:Catalogue:{ParsingOfficePlugin.PluginId}:ConverterEndpoint).";
            throw new PermanentPortException(exception.Message + guidance, exception);
        }

        progress.Report(new StageProgress(Stage, 1, "Parsed"));
        return new ParsedDocument
        {
            Info = new DocumentInfo { SourceFormat = format, ParserId = Descriptor.Id, ParserVersion = Descriptor.Version, PageCount = pages },
            Blocks = builder.Blocks,
        };
    }

    /// <summary>The OpenXML format of a legacy one.</summary>
    public static string OpenXmlFormat(string format) => format switch
    {
        "doc" => "docx",
        "xls" => "xlsx",
        "ppt" => "pptx",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, "Not a legacy Office format."),
    };

    internal static void Word(WordText text, DocumentBuilder builder)
    {
        Paragraphs(text.Body, builder);
        if (text.Footnotes.Count > 0)
        {
            builder.Heading(2, "Footnotes");
            Paragraphs(text.Footnotes, builder);
        }
    }

    internal static void PowerPoint(IReadOnlyList<PowerPointSlide> slides, bool notes, DocumentBuilder builder)
    {
        for (var index = 0; index < slides.Count; index++)
        {
            var slide = slides[index];
            builder.Heading(1, PptxParser.SlideHeading(index + 1, slide.Title?.Replace('\n', ' ')));
            foreach (var paragraph in slide.Body.SelectMany(text => text.Split('\n')))
            {
                builder.Paragraph(paragraph);
            }

            if (notes && slide.Notes.Count > 0)
            {
                builder.Paragraph("Notes: " + string.Join(' ', slide.Notes.Select(note => note.Replace('\n', ' '))));
            }
        }
    }

    private static void Paragraphs(IReadOnlyList<WordParagraph> paragraphs, DocumentBuilder builder)
    {
        var rows = new List<IReadOnlyList<string>>();
        foreach (var paragraph in paragraphs)
        {
            if (paragraph.IsRow)
            {
                rows.Add(paragraph.Cells);
                continue;
            }

            Table(rows, builder);
            builder.Paragraph(paragraph.Text);
        }

        Table(rows, builder);
    }

    private static void Table(List<IReadOnlyList<string>> rows, DocumentBuilder builder)
    {
        if (rows.Count == 0)
        {
            return;
        }

        var width = rows.Max(row => row.Count);
        builder.Table([.. rows.Select(row => (IReadOnlyList<string>)[.. row, .. Enumerable.Repeat(string.Empty, width - row.Count)])], firstRowIsHeader: CsvParser.HasHeader(rows));
        rows.Clear();
    }

    private static bool Records(ParserOptions options) =>
        options.Settings is { ValueKind: JsonValueKind.Object } settings && settings.TryGetProperty("mode", out var mode) && mode.ValueKind == JsonValueKind.String && mode.GetString() == "records";

    private static bool Notes(ParserOptions options) =>
        options.Settings is not { ValueKind: JsonValueKind.Object } settings || !settings.TryGetProperty("notes", out var notes) || notes.ValueKind != JsonValueKind.False;

    private async Task<ParsedDocument> ConvertAsync(byte[] bytes, string format, LegacyFormatException failure, ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        var target = OpenXmlFormat(format);
        progress.Report(new StageProgress(Stage, 0.2, string.Create(CultureInfo.InvariantCulture, $"Converting to .{target}")));
        var converted = await _converter!.ConvertAsync(bytes, format, target, cancellationToken).ConfigureAwait(false);
        IDocumentParser parser = target switch
        {
            "docx" => new DocxParser(blobs),
            "xlsx" => new XlsxParser(),
            _ => new PptxParser(blobs),
        };
        await using var content = new MemoryStream(converted, writable: false);
        var parsed = await parser.ParseAsync(
            request with { File = request.File with { Extension = target, Length = converted.Length }, Content = content },
            new Progress<StageProgress>(_ => { }),
            cancellationToken).ConfigureAwait(false);
        progress.Report(new StageProgress(Stage, 1, "Parsed"));
        return parsed with
        {
            Info = parsed.Info with { SourceFormat = format, ParserId = Descriptor.Id, ParserVersion = Descriptor.Version },
            Warnings = [.. parsed.Warnings, new StageWarning(Converted, $"The file was read through the office converter as .{target}: {failure.Message}")],
        };
    }
}
