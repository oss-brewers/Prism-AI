using System.ComponentModel.DataAnnotations;
using System.Globalization;
using Microsoft.Extensions.DataIngestion;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.SharedKernel;

namespace PrismRag.Plugins.Parsing.MarkItDown;

/// <summary>The settings of <c>parsing.markitdown</c>, read from <c>Prism:Rag:Plugins:Catalogue:parsing.markitdown</c>.</summary>
public sealed class MarkItDownOptions
{
    /// <summary>The <c>markitdown</c> program; with <see cref="McpEndpoint"/> unset, the adapter is unavailable without one.</summary>
    public string? ExecutablePath { get; set; }

    /// <summary>The address of a MarkItDown MCP server, used instead of the program when set.</summary>
    public Uri? McpEndpoint { get; set; }

    /// <summary>Whether the images of a document are extracted (the program only).</summary>
    public bool ExtractImages { get; set; }

    /// <summary>The formats read through MarkItDown.</summary>
    [MinLength(1)]
    public IList<string> Formats { get; } = ["pdf", "docx", "pptx", "xlsx", "html", "epub", "msg"];
}

/// <summary>
/// An ecosystem document reader as a parser (ADR-019; FR-PARSE-013): the reader of <c>Microsoft.Extensions.DataIngestion</c>
/// reads the file into its document of sections and elements, which become blocks of the common model: a header a heading
/// of its level, a paragraph a paragraph, a footer a running footer (left out when running headers and footers are removed),
/// a table a table, an image a figure whose image is stored. The reader gives page numbers, not boxes, so blocks carry no
/// positions. The reader is a preview library confined to this project.
/// </summary>
/// <param name="reader">The reader.</param>
/// <param name="blobs">Where the images go.</param>
/// <param name="formats">The formats it reads.</param>
public sealed class IngestionReaderAdapter(IngestionDocumentReader reader, IBlobStore blobs, IEnumerable<string> formats) : IDocumentParser
{
    /// <summary>The largest file the adapter reads.</summary>
    public const long MaximumBytes = 256L * 1024 * 1024;

    /// <inheritdoc />
    public ParserDescriptor Descriptor { get; } = new()
    {
        Id = "markitdown.reader",
        DisplayName = "MarkItDown",
        Version = "1.0",
        Formats = [.. formats.Select(format => string.Concat(format.Select(char.ToLowerInvariant))).Distinct(StringComparer.Ordinal)],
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
        IngestionDocument document;
        try
        {
            document = await reader.ReadAsync(request.Content, request.File.FileName, request.File.MediaType ?? "application/octet-stream", cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or PortException))
        {
            throw new PermanentPortException($"The document reader could not read the file: {exception.Message}", exception);
        }

        progress.Report(new StageProgress("parse", 0.8, "Read"));
        var builder = new DocumentBuilder();
        var images = new List<ImageAsset>();
        var pages = 0;
        foreach (var element in Flatten(document.Sections))
        {
            cancellationToken.ThrowIfCancellationRequested();
            pages = Math.Max(pages, element.PageNumber ?? 0);
            switch (element)
            {
                case IngestionDocumentHeader header:
                    if (!string.IsNullOrWhiteSpace(header.Text))
                    {
                        builder.Heading(Math.Clamp(header.Level ?? 1, 1, 6), header.Text.Trim());
                    }

                    break;
                case IngestionDocumentFooter footer:
                    if (!request.Options.RemoveHeadersAndFooters && !string.IsNullOrWhiteSpace(footer.Text))
                    {
                        builder.Add(order => new HeaderFooterBlock(false, footer.Text.Trim()) { Order = order });
                    }

                    break;
                case IngestionDocumentTable table:
                    var rows = new List<IReadOnlyList<string>>();
                    for (var row = 0; row < table.Cells.GetLength(0); row++)
                    {
                        rows.Add([.. Enumerable.Range(0, table.Cells.GetLength(1)).Select(column => table.Cells[row, column]?.Text?.Trim() ?? string.Empty)]);
                    }

                    if (rows.Count > 0)
                    {
                        builder.Table(rows, firstRowIsHeader: true);
                    }

                    break;
                case IngestionDocumentImage image when image.Content is { IsEmpty: false } content:
                    var bytes = content.ToArray();
                    var mediaType = image.MediaType ?? "image/png";
                    var id = string.Create(CultureInfo.InvariantCulture, $"img-{images.Count + 1}");
                    var key = BlobKey.DocumentImage(request.Workspace, request.Document, ContentHash.OfBytes(bytes).ToHex(), mediaType == "image/jpeg" ? "jpg" : "png");
                    using (var stream = new MemoryStream(bytes, writable: false))
                    {
                        await blobs.PutAsync(key, stream, new BlobPutOptions { ContentType = mediaType }, cancellationToken).ConfigureAwait(false);
                    }

                    images.Add(new ImageAsset(id, key, mediaType, 0, 0));
                    builder.Add(order => new FigureBlock(id, string.IsNullOrWhiteSpace(image.AlternativeText) ? null : image.AlternativeText) { Order = order });
                    break;
                case IngestionDocumentParagraph paragraph:
                    builder.Paragraph(paragraph.Text ?? string.Empty);
                    break;
            }
        }

        progress.Report(new StageProgress("parse", 1, "Parsed"));
        return new ParsedDocument
        {
            Info = new DocumentInfo { SourceFormat = request.File.Extension, ParserId = Descriptor.Id, ParserVersion = Descriptor.Version, PageCount = pages > 0 ? pages : null },
            Blocks = builder.Blocks,
            Images = images,
        };
    }

    // The elements of the sections in order, those of a section within a section included.
    private static IEnumerable<IngestionDocumentElement> Flatten(IEnumerable<IngestionDocumentElement> elements)
    {
        foreach (var element in elements)
        {
            if (element is IngestionDocumentSection section)
            {
                foreach (var inner in Flatten(section.Elements))
                {
                    yield return inner;
                }
            }
            else
            {
                yield return element;
            }
        }
    }
}
