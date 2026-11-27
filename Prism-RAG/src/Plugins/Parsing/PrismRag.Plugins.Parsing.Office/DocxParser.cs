using System.Globalization;
using System.Net;
using System.Text;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.SharedKernel;
using Drawing = DocumentFormat.OpenXml.Drawing;
using TableCell = DocumentFormat.OpenXml.Wordprocessing.TableCell;
using WordprocessingDrawing = DocumentFormat.OpenXml.Drawing.Wordprocessing;
using WordText = DocumentFormat.OpenXml.Wordprocessing.Text;

namespace PrismRag.Plugins.Parsing.Office;

/// <summary>
/// Word documents (DOCX) through OpenXML (design document 05, section 7): heading levels from the paragraph styles and
/// outline levels, list items with their depth and kind from the numbering, tables as HTML with merged cells, images
/// stored in the blob store and placed as figures, and running headers and footers when the options keep them. A DOCX
/// has no pages to place blocks on, so blocks carry their order only.
/// </summary>
/// <param name="blobs">Where extracted images are stored.</param>
public sealed class DocxParser(IBlobStore blobs) : IDocumentParser
{
    /// <summary>The largest file the parser reads.</summary>
    public const long MaximumBytes = 512L * 1024 * 1024;

    private const long EmusPerPixel = 9525;

    /// <inheritdoc />
    public ParserDescriptor Descriptor { get; } = new() { Id = "office.docx", DisplayName = "Word (DOCX)", Version = "1.0", Formats = ["docx"] };

    /// <inheritdoc />
    public bool CanParse(SourceFileInfo file, ParserOptions options)
    {
        ArgumentNullException.ThrowIfNull(file);
        return string.Equals(file.Extension, "docx", StringComparison.OrdinalIgnoreCase) && file.Length <= MaximumBytes;
    }

    /// <inheritdoc />
    public async Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(progress);
        cancellationToken.ThrowIfCancellationRequested();
        using var buffer = new MemoryStream();
        await request.Content.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        buffer.Position = 0;
        progress.Report(new StageProgress("parse", 0.1, "Read"));

        WordprocessingDocument word;
        try
        {
            word = WordprocessingDocument.Open(buffer, isEditable: false);
        }
        catch (Exception exception) when (exception is OpenXmlPackageException or FileFormatException or InvalidDataException or IOException)
        {
            throw new PermanentPortException($"The file is not a Word document that can be read: {exception.Message}", exception);
        }

        using (word)
        {
            var body = word.MainDocumentPart?.Document?.Body ?? throw new PermanentPortException("The Word document has no body.");
            var reader = new Reader(word, request, blobs);
            if (!request.Options.RemoveHeadersAndFooters)
            {
                reader.Running(word.MainDocumentPart!.HeaderParts.Select(part => part.Header), isHeader: true);
            }

            var elements = body.ChildElements.ToList();
            for (var index = 0; index < elements.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await reader.ElementAsync(elements[index], cancellationToken).ConfigureAwait(false);
                progress.Report(new StageProgress("parse", 0.1 + (0.9 * (index + 1) / elements.Count)));
            }

            if (!request.Options.RemoveHeadersAndFooters)
            {
                reader.Running(word.MainDocumentPart!.FooterParts.Select(part => part.Footer), isHeader: false);
            }

            progress.Report(new StageProgress("parse", 1, "Parsed"));
            var properties = word.PackageProperties;
            return new ParsedDocument
            {
                Info = new DocumentInfo
                {
                    SourceFormat = "docx",
                    ParserId = Descriptor.Id,
                    ParserVersion = Descriptor.Version,
                    Title = string.IsNullOrWhiteSpace(properties.Title) ? null : properties.Title,
                    Author = string.IsNullOrWhiteSpace(properties.Creator) ? null : properties.Creator,
                    Language = string.IsNullOrWhiteSpace(properties.Language) ? null : properties.Language,
                },
                Blocks = reader.Builder.Blocks,
                Images = reader.Images,
            };
        }
    }

    /// <summary>Reads the body of one document into blocks.</summary>
    private sealed class Reader(WordprocessingDocument word, ParseRequest request, IBlobStore blobs)
    {
        private readonly Dictionary<string, Style> _styles = (word.MainDocumentPart?.StyleDefinitionsPart?.Styles?.Elements<Style>() ?? [])
            .Where(style => style.StyleId?.Value is not null)
            .GroupBy(style => style.StyleId!.Value!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);

        private readonly Numbering? _numbering = word.MainDocumentPart?.NumberingDefinitionsPart?.Numbering;

        public DocumentBuilder Builder { get; } = new();

        public List<ImageAsset> Images { get; } = [];

        public async Task ElementAsync(OpenXmlElement element, CancellationToken cancellationToken)
        {
            switch (element)
            {
                case Paragraph paragraph:
                    await ParagraphAsync(paragraph, cancellationToken).ConfigureAwait(false);
                    break;
                case Table table:
                    Table(table);
                    break;
                case SdtBlock content:
                    foreach (var child in content.SdtContentBlock?.ChildElements ?? [])
                    {
                        await ElementAsync(child, cancellationToken).ConfigureAwait(false);
                    }

                    break;
            }
        }

        public void Running(IEnumerable<OpenXmlCompositeElement?> parts, bool isHeader)
        {
            foreach (var part in parts)
            {
                var text = string.Join(' ', part?.Descendants<Paragraph>().Select(Text).Where(line => line.Length > 0) ?? []);
                if (text.Length > 0)
                {
                    Builder.Add(order => new HeaderFooterBlock(isHeader, text) { Order = order });
                }
            }
        }

        private async Task ParagraphAsync(Paragraph paragraph, CancellationToken cancellationToken)
        {
            foreach (var blip in paragraph.Descendants<Drawing.Blip>())
            {
                await FigureAsync(paragraph, blip, cancellationToken).ConfigureAwait(false);
            }

            var text = Text(paragraph);
            if (text.Length == 0)
            {
                return;
            }

            var styleId = paragraph.ParagraphProperties?.ParagraphStyleId?.Val?.Value;
            if (HeadingLevel(paragraph, styleId) is { } level)
            {
                Builder.Heading(level, text);
                return;
            }

            if (ListLevel(paragraph, styleId) is { } list)
            {
                Builder.Add(order => new ListItemBlock(list.Depth, list.Ordered, text) { Order = order });
                return;
            }

            Builder.Paragraph(text);
        }

        private async Task FigureAsync(Paragraph paragraph, Drawing.Blip blip, CancellationToken cancellationToken)
        {
            if (blip.Embed?.Value is not { } relationship || word.MainDocumentPart!.GetPartById(relationship) is not ImagePart image)
            {
                return;
            }

            byte[] bytes;
            using (var stream = image.GetStream(FileMode.Open, FileAccess.Read))
            using (var copy = new MemoryStream())
            {
                await stream.CopyToAsync(copy, cancellationToken).ConfigureAwait(false);
                bytes = copy.ToArray();
            }

            var extension = image.ContentType switch
            {
                "image/png" => "png",
                "image/jpeg" => "jpg",
                "image/gif" => "gif",
                "image/bmp" => "bmp",
                "image/tiff" => "tiff",
                "image/svg+xml" => "svg",
                _ => "bin",
            };
            var id = string.Create(CultureInfo.InvariantCulture, $"img-{Images.Count + 1}");
            var key = BlobKey.DocumentImage(request.Workspace, request.Document, ContentHash.OfBytes(bytes).ToHex(), extension);
            using (var content = new MemoryStream(bytes))
            {
                await blobs.PutAsync(key, content, new BlobPutOptions { ContentType = image.ContentType }, cancellationToken).ConfigureAwait(false);
            }

            var inline = blip.Ancestors<WordprocessingDrawing.Inline>().FirstOrDefault();
            var anchor = blip.Ancestors<WordprocessingDrawing.Anchor>().FirstOrDefault();
            var extent = inline?.Extent ?? anchor?.Extent;
            var properties = inline?.DocProperties ?? anchor?.GetFirstChild<WordprocessingDrawing.DocProperties>();
            var width = (int)((extent?.Cx?.Value ?? 0) / EmusPerPixel);
            var height = (int)((extent?.Cy?.Value ?? 0) / EmusPerPixel);
            Images.Add(new ImageAsset(id, key, image.ContentType, width, height));
            var caption = properties?.Description?.Value is { Length: > 0 } description ? description : properties?.Title?.Value;
            Builder.Add(order => new FigureBlock(id, string.IsNullOrWhiteSpace(caption) ? null : caption) { Order = order });
        }

        private void Table(Table table)
        {
            var cells = new List<Abstractions.Documents.TableCell>();
            var starts = new Dictionary<int, int>();
            var rows = table.Elements<TableRow>().ToList();
            for (var row = 0; row < rows.Count; row++)
            {
                var column = 0;
                foreach (var cell in rows[row].Elements<TableCell>())
                {
                    var properties = cell.TableCellProperties;
                    var span = (int)(properties?.GridSpan?.Val?.Value ?? 1);
                    var merge = properties?.VerticalMerge;
                    if (merge is not null && merge.Val?.Value != MergedCellValues.Restart && starts.TryGetValue(column, out var above))
                    {
                        cells[above] = cells[above] with { RowSpan = cells[above].RowSpan + 1 };
                    }
                    else
                    {
                        var header = rows[row].TableRowProperties?.GetFirstChild<TableHeader>() is not null;
                        var text = string.Join(' ', cell.Elements<Paragraph>().Select(Text).Where(line => line.Length > 0));
                        cells.Add(new Abstractions.Documents.TableCell(row, column, text, 1, span, header));
                        if (merge is not null)
                        {
                            starts[column] = cells.Count - 1;
                        }
                        else
                        {
                            starts.Remove(column);
                        }
                    }

                    column += span;
                }
            }

            Builder.Add(order => new TableBlock(Html(cells), cells) { Order = order });
        }

        private static string Html(List<Abstractions.Documents.TableCell> cells)
        {
            var html = new StringBuilder("<table>");
            foreach (var row in cells.GroupBy(cell => cell.Row).OrderBy(group => group.Key))
            {
                html.Append("<tr>");
                foreach (var cell in row.OrderBy(cell => cell.Column))
                {
                    var tag = cell.IsHeader ? "th" : "td";
                    html.Append('<').Append(tag);
                    if (cell.RowSpan > 1)
                    {
                        html.Append(CultureInfo.InvariantCulture, $" rowspan=\"{cell.RowSpan}\"");
                    }

                    if (cell.ColumnSpan > 1)
                    {
                        html.Append(CultureInfo.InvariantCulture, $" colspan=\"{cell.ColumnSpan}\"");
                    }

                    html.Append('>').Append(WebUtility.HtmlEncode(cell.Text)).Append("</").Append(tag).Append('>');
                }

                html.Append("</tr>");
            }

            return html.Append("</table>").ToString();
        }

        private int? HeadingLevel(Paragraph paragraph, string? styleId)
        {
            if (paragraph.ParagraphProperties?.OutlineLevel?.Val?.Value is { } outline && outline < 9)
            {
                return outline + 1;
            }

            for (var style = Find(styleId); style is not null; style = Find(style.BasedOn?.Val?.Value))
            {
                if (style.StyleParagraphProperties?.OutlineLevel?.Val?.Value is { } level && level < 9)
                {
                    return level + 1;
                }

                var name = style.StyleName?.Val?.Value ?? string.Empty;
                if (name.Equals("Title", StringComparison.OrdinalIgnoreCase))
                {
                    return 1;
                }

                if (name.StartsWith("heading ", StringComparison.OrdinalIgnoreCase) && int.TryParse(name["heading ".Length..], NumberStyles.None, CultureInfo.InvariantCulture, out var numbered) && numbered is >= 1 and <= 9)
                {
                    return numbered;
                }
            }

            return null;
        }

        private (int Depth, bool Ordered)? ListLevel(Paragraph paragraph, string? styleId)
        {
            var numbering = paragraph.ParagraphProperties?.NumberingProperties;
            for (var style = Find(styleId); numbering is null && style is not null; style = Find(style.BasedOn?.Val?.Value))
            {
                numbering = style.StyleParagraphProperties?.NumberingProperties;
            }

            if (numbering?.NumberingId?.Val?.Value is not { } numberId || numberId == 0)
            {
                return null;
            }

            // A style such as "List Bullet 2" nests by its own indentation at level 0: its number gives the depth.
            var depth = Math.Max(numbering.NumberingLevelReference?.Val?.Value ?? 0, StyleDepth(styleId));
            var instance = _numbering?.Elements<NumberingInstance>().FirstOrDefault(item => item.NumberID?.Value == numberId);
            var abstractId = instance?.AbstractNumId?.Val?.Value;
            var definition = _numbering?.Elements<AbstractNum>().FirstOrDefault(item => item.AbstractNumberId?.Value == abstractId);
            var format = definition?.Elements<Level>().FirstOrDefault(level => level.LevelIndex?.Value == depth)?.NumberingFormat?.Val?.Value;
            var ordered = format is not null && format != NumberFormatValues.Bullet && format != NumberFormatValues.None;
            return (depth, ordered);
        }

        private int StyleDepth(string? styleId)
        {
            var name = Find(styleId)?.StyleName?.Val?.Value;
            return name is not null && name.StartsWith("List ", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(name.AsSpan(name.LastIndexOf(' ') + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number is >= 2 and <= 9
                ? number - 1
                : 0;
        }

        private Style? Find(string? styleId) => styleId is not null && _styles.TryGetValue(styleId, out var style) ? style : null;

        private static string Text(Paragraph paragraph)
        {
            var text = new StringBuilder();
            foreach (var element in paragraph.Descendants())
            {
                switch (element)
                {
                    case WordText run:
                        text.Append(run.Text);
                        break;
                    case TabChar or Break or CarriageReturn:
                        text.Append(' ');
                        break;
                }
            }

            return string.Join(' ', text.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        }
    }
}
