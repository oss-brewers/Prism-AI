using System.Collections.Frozen;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Markdig;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Storage;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Tenancy;
using Word = DocumentFormat.OpenXml.Wordprocessing;

namespace PrismRag.Plugins.Nodes;

/// <summary>A document the generator made: its file name, media type and bytes.</summary>
/// <param name="Name">The file name with its extension.</param>
/// <param name="MediaType">The media type.</param>
/// <param name="Content">The bytes.</param>
public sealed record GeneratedDocument(string Name, string MediaType, ReadOnlyMemory<byte> Content);

/// <summary>
/// The writers of the document generator (FR-AGT-028): text and Markdown as they are, HTML from Markdown, DOCX with a
/// paragraph per line and headings, XLSX with a sheet of rows, and PDF with the text set on A4 pages.
/// </summary>
public static partial class DocumentWriters
{
    /// <summary>The formats.</summary>
    public static IReadOnlyList<string> Formats { get; } = ["pdf", "docx", "xlsx", "html", "markdown", "txt"];

    /// <summary>A document of the content in a format; rows, when given, are the sheet of an XLSX.</summary>
    public static GeneratedDocument Write(string format, string fileName, string content, IReadOnlyList<IReadOnlyList<string>>? rows = null)
    {
        ArgumentNullException.ThrowIfNull(content);
        var name = SafeName(fileName);
        return format switch
        {
            "txt" => new($"{name}.txt", "text/plain", Encoding.UTF8.GetBytes(content)),
            "markdown" => new($"{name}.md", "text/markdown", Encoding.UTF8.GetBytes(content)),
            "html" => new($"{name}.html", "text/html", Encoding.UTF8.GetBytes(Html(name, content))),
            "docx" => new($"{name}.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document", Docx(content)),
            "xlsx" => new($"{name}.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", Xlsx(rows ?? [.. content.Split('\n').Select(line => (IReadOnlyList<string>)[line.TrimEnd('\r')])])),
            "pdf" => new($"{name}.pdf", "application/pdf", Pdf(content)),
            _ => throw new ArgumentOutOfRangeException(nameof(format), format, $"The format is one of {string.Join(", ", Formats)}."),
        };
    }

    /// <summary>The rows of a sheet from a value: objects (their keys as the header), lists, or single values.</summary>
    public static IReadOnlyList<IReadOnlyList<string>>? Rows(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array || value.GetArrayLength() == 0)
        {
            return null;
        }

        var items = value.EnumerateArray().ToList();
        if (items.All(item => item.ValueKind == JsonValueKind.Object))
        {
            var header = items.SelectMany(item => item.EnumerateObject().Select(property => property.Name)).Distinct(StringComparer.Ordinal).ToList();
            return [header, .. items.Select(item => (IReadOnlyList<string>)[.. header.Select(key => item.TryGetProperty(key, out var cell) ? DataConditions.TextOf(cell) : string.Empty)])];
        }

        return [.. items.Select(item => item.ValueKind == JsonValueKind.Array
            ? (IReadOnlyList<string>)[.. item.EnumerateArray().Select(DataConditions.TextOf)]
            : [DataConditions.TextOf(item)])];
    }

    private static string SafeName(string? name)
    {
        var cleaned = new string([.. (string.IsNullOrWhiteSpace(name) ? "document" : name.Trim()).Select(character => char.IsLetterOrDigit(character) || character is '-' or '_' or ' ' ? character : '_')]);
        return cleaned.Length > 100 ? cleaned[..100] : cleaned;
    }

    private static string Html(string title, string markdown) =>
        $"<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\"><title>{System.Net.WebUtility.HtmlEncode(title)}</title></head><body>\n{Markdown.ToHtml(markdown, new MarkdownPipelineBuilder().DisableHtml().UseAdvancedExtensions().Build())}</body></html>\n";

    private static byte[] Docx(string content)
    {
        using var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            var body = new Word.Body();
            foreach (var raw in content.Split('\n'))
            {
                var line = raw.TrimEnd('\r');
                var level = line.TakeWhile(character => character == '#').Count();
                var heading = level is > 0 and <= 6 && line.Length > level && line[level] == ' ';
                var text = heading ? line[(level + 1)..] : line;
                var run = new Word.Run(new Word.Text(text) { Space = SpaceProcessingModeValues.Preserve });
                if (heading)
                {
                    run.RunProperties = new Word.RunProperties(new Word.Bold(), new Word.FontSize { Val = (36 - (level * 4)).ToString(CultureInfo.InvariantCulture) });
                }

                body.Append(new Word.Paragraph(run));
            }

            main.Document = new Word.Document(body);
            main.Document.Save();
        }

        return stream.ToArray();
    }

    private static byte[] Xlsx(IReadOnlyList<IReadOnlyList<string>> rows)
    {
        using var stream = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var workbook = document.AddWorkbookPart();
            workbook.Workbook = new Workbook();
            var sheetPart = workbook.AddNewPart<WorksheetPart>();
            var data = new SheetData();
            for (var index = 0; index < rows.Count; index++)
            {
                var row = new Row { RowIndex = (uint)(index + 1) };
                foreach (var value in rows[index])
                {
                    row.Append(IsNumber(value)
                        ? new Cell { DataType = CellValues.Number, CellValue = new CellValue(value) }
                        : new Cell { DataType = CellValues.InlineString, InlineString = new InlineString(new Text(value) { Space = SpaceProcessingModeValues.Preserve }) });
                }

                data.Append(row);
            }

            sheetPart.Worksheet = new Worksheet(data);
            workbook.Workbook.AppendChild(new Sheets(new Sheet { Id = workbook.GetIdOfPart(sheetPart), SheetId = 1, Name = "Sheet1" }));
            workbook.Workbook.Save();
        }

        return stream.ToArray();
    }

    // Text is a number of a sheet only when the sheet keeps all of it: a code such as 007 or a telephone number with its
    // plus sign is text, and so is a number of more than the fifteen digits a spreadsheet keeps (D-R1-90).
    private static bool IsNumber(string value) => NumberPattern().IsMatch(value) && value.Count(char.IsAsciiDigit) <= 15;

    [GeneratedRegex(@"^-?(0|[1-9][0-9]*)(\.[0-9]+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();

    // A PDF of the text on A4 pages in Helvetica, 11 points, lines wrapped at 90 characters, 56 lines a page. The text is
    // written in the WinAnsi encoding of the standard fonts; a character outside it is set as '?'.
    private static byte[] Pdf(string content)
    {
        var lines = content.Replace("\r", string.Empty, StringComparison.Ordinal).Split('\n').SelectMany(line => Wrap(line, 90)).ToList();
        var pages = lines.Chunk(56).ToList();
        if (pages.Count == 0)
        {
            pages.Add([]);
        }

        var latin = Encoding.Latin1;
        using var stream = new MemoryStream();
        var offsets = new List<long>();
        void Write(string text) => stream.Write(latin.GetBytes(text));
        void Object(int number, string body)
        {
            offsets.Add(stream.Position);
            Write($"{number.ToString(CultureInfo.InvariantCulture)} 0 obj\n{body}\nendobj\n");
        }

        Write("%PDF-1.4\n");
        var fontObject = 3;
        var firstPage = 4;
        var kids = string.Join(' ', Enumerable.Range(0, pages.Count).Select(index => $"{(firstPage + (index * 2)).ToString(CultureInfo.InvariantCulture)} 0 R"));
        Object(1, "<< /Type /Catalog /Pages 2 0 R >>");
        Object(2, $"<< /Type /Pages /Kids [{kids}] /Count {pages.Count.ToString(CultureInfo.InvariantCulture)} >>");
        Object(fontObject, "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>");
        for (var index = 0; index < pages.Count; index++)
        {
            var page = firstPage + (index * 2);
            var text = new StringBuilder("BT /F1 11 Tf 14 TL 56 790 Td\n");
            foreach (var line in pages[index])
            {
                text.Append('(').Append(Escape(line)).Append(") Tj T*\n");
            }

            text.Append("ET");
            Object(page, $"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Resources << /Font << /F1 {fontObject.ToString(CultureInfo.InvariantCulture)} 0 R >> >> /Contents {(page + 1).ToString(CultureInfo.InvariantCulture)} 0 R >>");
            var streamText = text.ToString();
            Object(page + 1, $"<< /Length {latin.GetByteCount(streamText).ToString(CultureInfo.InvariantCulture)} >>\nstream\n{streamText}\nendstream");
        }

        var xref = stream.Position;
        Write($"xref\n0 {(offsets.Count + 1).ToString(CultureInfo.InvariantCulture)}\n0000000000 65535 f \n");
        foreach (var offset in offsets)
        {
            Write($"{offset.ToString("D10", CultureInfo.InvariantCulture)} 00000 n \n");
        }

        Write($"trailer\n<< /Size {(offsets.Count + 1).ToString(CultureInfo.InvariantCulture)} /Root 1 0 R >>\nstartxref\n{xref.ToString(CultureInfo.InvariantCulture)}\n%%EOF\n");
        return stream.ToArray();
    }

    private static IEnumerable<string> Wrap(string line, int width)
    {
        if (line.Length <= width)
        {
            yield return line;
            yield break;
        }

        var rest = line;
        while (rest.Length > width)
        {
            var cut = rest.LastIndexOf(' ', width, StringComparison.Ordinal);
            cut = cut <= 0 ? width : cut;
            yield return rest[..cut];
            rest = rest[cut..].TrimStart();
        }

        yield return rest;
    }

    private static string Escape(string line)
    {
        var builder = new StringBuilder(line.Length);
        foreach (var character in line)
        {
            var mapped = character is >= ' ' and <= '~' or >= ' ' and <= 'ÿ' ? character : '?';
            if (mapped is '(' or ')' or '\\')
            {
                builder.Append('\\');
            }

            builder.Append(mapped);
        }

        return builder.ToString();
    }
}

/// <summary>
/// Document generator (FR-AGT-028): writes content, its references and templates rendered as the node's configuration
/// is, as a PDF, DOCX, XLSX, HTML, Markdown or text file; rows given make the sheet of an XLSX. The file is kept as an
/// attachment of the run and given as the <c>file</c> output.
/// </summary>
public sealed class DocumentGeneratorNodeFactory() : FlowNodeFactory(new NodeDescriptor
{
    TypeId = TypeIdValue,
    DisplayName = "Document generator",
    Category = NodeCategory.Agent,
    Description = "Writes content into a PDF, DOCX, XLSX, HTML, Markdown or text file, kept as an attachment.",
    ConfigSchema = JsonSchemaDocument.Parse("""
        {"type":"object","properties":{
          "format":{"type":"string","enum":["pdf","docx","xlsx","html","markdown","txt"],"title":"Format"},
          "fileName":{"type":"string","title":"File name, without its extension"},
          "content":{"type":"string","title":"Content, with references to variables"},
          "rows":{"title":"Rows of the sheet, for XLSX"}
        },"required":["format","content"]}
        """),
    Outputs = [new NodePort(CanvasEdge.DefaultPort, "message")],
    OutputValues = [new NodeValue("file", NodeValueTypes.Object, "The file: its name, media type, blob key and size.")],
    UiHints = new Dictionary<string, string>(StringComparer.Ordinal) { ["icon"] = "document" }.ToFrozenDictionary(StringComparer.Ordinal),
})
{
    /// <summary>The node's type.</summary>
    public const string TypeIdValue = "document-generator";

    /// <summary>The code of a node that could not keep its file.</summary>
    public const string FailedCode = "document_generator.failed";

    /// <inheritdoc />
    protected override NodeExecutor Create(string executorId, NodeDefinition node, IServiceProvider services) => new Executor(executorId, node, services);

    private sealed class Executor(string executorId, NodeDefinition node, IServiceProvider services) : NodeExecutor(executorId, node, services)
    {
        private readonly IServiceProvider _services = services;

        protected override async ValueTask<NodeResult> ExecuteAsync(NodeExecution execution, CancellationToken cancellationToken)
        {
            var format = Text(execution.Inputs, "format") ?? "txt";
            if (!DocumentWriters.Formats.Contains(format, StringComparer.Ordinal))
            {
                throw new NodeFailedException(FailedCode, $"The format is one of {string.Join(", ", DocumentWriters.Formats)}.");
            }

            var content = execution.Inputs.TryGetProperty("content", out var given) ? DataConditions.TextOf(given) : string.Empty;
            var rows = execution.Inputs.TryGetProperty("rows", out var sheet) ? DocumentWriters.Rows(sheet) : null;
            var document = DocumentWriters.Write(format, Text(execution.Inputs, "fileName") ?? NodeId, content, rows);
            if (execution.Run is not { } run || (execution.Run?.Workspace ?? WorkspaceScope.CurrentWorkspace) is not { } workspace || _services.GetService<IBlobStore>() is not { } blobs)
            {
                // Outside a run, as when a node is tried alone, there is nowhere to keep the file: it is described only.
                return NodeResult.WithOutputs(new { file = new { name = document.Name, mediaType = document.MediaType, sizeBytes = (long)document.Content.Length } });
            }

            var key = BlobKey.Run(workspace, run.Run, $"documents/{NodeId}/{execution.Step.ToString(CultureInfo.InvariantCulture)}/{document.Name}");
            using (var stream = new MemoryStream(document.Content.ToArray()))
            {
                await blobs.PutAsync(key, stream, new BlobPutOptions { ContentType = document.MediaType }, cancellationToken).ConfigureAwait(false);
            }

            await execution.Context.AddEventAsync(new NodeAttachmentEvent(NodeId, document.Name, document.MediaType, key.ToString(), document.Content.Length), cancellationToken).ConfigureAwait(false);
            return NodeResult.WithOutputs(new { file = new { name = document.Name, mediaType = document.MediaType, blobKey = key.ToString(), sizeBytes = (long)document.Content.Length } });
        }
    }
}
