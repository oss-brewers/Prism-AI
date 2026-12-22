using System.Globalization;
using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Storage;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.SharedKernel;
using Drawing = DocumentFormat.OpenXml.Drawing;
using Presentation = DocumentFormat.OpenXml.Presentation;

namespace PrismRag.Plugins.Parsing.Office;

/// <summary>
/// PowerPoint presentations (.pptx; design document 05, section 7, FR-PARSE-022): one section per slide, headed by its number
/// and title, with the text of its shapes in the order of their places on the slide (top to bottom, then left to right, the
/// order on the slide breaking ties), its tables, its pictures as images, and the text of its notes unless the setting
/// <c>notes</c> is false.
/// </summary>
/// <param name="blobs">Where the pictures go.</param>
public sealed class PptxParser(IBlobStore blobs) : IDocumentParser
{
    /// <summary>The largest file the parser reads.</summary>
    public const long MaximumBytes = 512L * 1024 * 1024;

    /// <inheritdoc />
    public ParserDescriptor Descriptor { get; } = new()
    {
        Id = "office.pptx",
        DisplayName = "PowerPoint (PPTX)",
        Version = "1.0",
        Formats = ["pptx"],
        OptionsSchema = Abstractions.Common.JsonSchemaDocument.Parse("""{"type":"object","properties":{"notes":{"type":"boolean","default":true}},"additionalProperties":false}"""),
    };

    /// <inheritdoc />
    public bool CanParse(SourceFileInfo file, ParserOptions options)
    {
        ArgumentNullException.ThrowIfNull(file);
        return string.Equals(file.Extension, "pptx", StringComparison.OrdinalIgnoreCase) && file.Length <= MaximumBytes;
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
        PresentationDocument presentation;
        try
        {
            presentation = PresentationDocument.Open(buffer, isEditable: false);
        }
        catch (Exception exception) when (exception is OpenXmlPackageException or FileFormatException or InvalidDataException or IOException)
        {
            throw new PermanentPortException($"The file is not a PowerPoint presentation that can be read: {exception.Message}", exception);
        }

        using (presentation)
        {
            var part = presentation.PresentationPart ?? throw new PermanentPortException("The presentation has no presentation part.");
            var notes = request.Options.Settings is not { ValueKind: JsonValueKind.Object } settings || !settings.TryGetProperty("notes", out var value) || value.ValueKind != JsonValueKind.False;
            var slides = part.Presentation?.SlideIdList?.Elements<Presentation.SlideId>()
                .Select(id => id.RelationshipId?.Value is { } relationship ? part.GetPartById(relationship) as SlidePart : null)
                .OfType<SlidePart>()
                .ToList() ?? [];
            var builder = new DocumentBuilder();
            var images = new List<ImageAsset>();
            for (var index = 0; index < slides.Count; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                await SlideAsync(slides[index], index + 1, notes, builder, images, request, cancellationToken).ConfigureAwait(false);
                progress.Report(new StageProgress("parse", (index + 1.0) / slides.Count, string.Create(CultureInfo.InvariantCulture, $"Slide {index + 1} of {slides.Count}")));
            }

            progress.Report(new StageProgress("parse", 1, "Parsed"));
            var properties = presentation.PackageProperties;
            return new ParsedDocument
            {
                Info = new DocumentInfo
                {
                    SourceFormat = "pptx",
                    ParserId = Descriptor.Id,
                    ParserVersion = Descriptor.Version,
                    Title = string.IsNullOrWhiteSpace(properties.Title) ? null : properties.Title,
                    Author = string.IsNullOrWhiteSpace(properties.Creator) ? null : properties.Creator,
                    PageCount = slides.Count,
                },
                Blocks = builder.Blocks,
                Images = images,
            };
        }
    }

    /// <summary>The heading of a slide: its number and, when it has one, its title.</summary>
    public static string SlideHeading(int number, string? title) =>
        string.IsNullOrWhiteSpace(title) ? string.Create(CultureInfo.InvariantCulture, $"Slide {number}") : string.Create(CultureInfo.InvariantCulture, $"Slide {number}: {title.Trim()}");

    private static string TextOf(OpenXmlElement body) =>
        string.Join('\n', body.Descendants<Drawing.Paragraph>().Select(paragraph => string.Concat(paragraph.Descendants<Drawing.Text>().Select(text => text.Text)).Trim()).Where(text => text.Length > 0));

    private static bool IsTitle(Presentation.Shape shape) =>
        shape.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?.PlaceholderShape?.Type?.Value is { } type
        && (type == Presentation.PlaceholderValues.Title || type == Presentation.PlaceholderValues.CenteredTitle);

    private static (long Y, long X) Place(OpenXmlElement element)
    {
        var offset = element.Descendants<Drawing.Offset>().FirstOrDefault();
        return (offset?.Y?.Value ?? long.MaxValue, offset?.X?.Value ?? long.MaxValue);
    }

    private async Task SlideAsync(SlidePart slide, int number, bool notes, DocumentBuilder builder, List<ImageAsset> images, ParseRequest request, CancellationToken cancellationToken)
    {
        var tree = slide.Slide?.CommonSlideData?.ShapeTree;
        var elements = tree?.ChildElements.Select((element, z) => (Element: element, Z: z)).ToList() ?? [];
        var title = elements.Select(item => item.Element).OfType<Presentation.Shape>().FirstOrDefault(IsTitle) is { TextBody: { } titleBody } ? TextOf(titleBody) : null;
        builder.Heading(1, SlideHeading(number, title));
        foreach (var (element, _) in elements.OrderBy(item => Place(item.Element).Y).ThenBy(item => Place(item.Element).X).ThenBy(item => item.Z))
        {
            switch (element)
            {
                case Presentation.Shape shape when !IsTitle(shape) && shape.TextBody is { } body:
                    foreach (var paragraph in TextOf(body).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                    {
                        builder.Paragraph(paragraph);
                    }

                    break;
                case Presentation.GraphicFrame frame when frame.Descendants<Drawing.Table>().FirstOrDefault() is { } table:
                    var rows = table.Elements<Drawing.TableRow>().Select(row => (IReadOnlyList<string>)[.. row.Elements<Drawing.TableCell>().Select(cell => cell.TextBody is null ? string.Empty : TextOf(cell.TextBody).Replace('\n', ' '))]).ToList();
                    if (rows.Count > 0)
                    {
                        var width = rows.Max(row => row.Count);
                        builder.Table([.. rows.Select(row => (IReadOnlyList<string>)[.. row, .. Enumerable.Repeat(string.Empty, width - row.Count)])], firstRowIsHeader: true);
                    }

                    break;
                case Presentation.GroupShape group:
                    foreach (var paragraph in group.Descendants<Presentation.Shape>().Where(shape => shape.TextBody is not null).SelectMany(shape => TextOf(shape.TextBody!).Split('\n', StringSplitOptions.RemoveEmptyEntries)))
                    {
                        builder.Paragraph(paragraph);
                    }

                    break;
                case Presentation.Picture picture when picture.BlipFill?.Blip?.Embed?.Value is { } relationship && slide.GetPartById(relationship) is ImagePart image:
                    await PictureAsync(image, picture, builder, images, request, cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        if (notes && slide.NotesSlidePart?.NotesSlide?.CommonSlideData?.ShapeTree is { } notesTree)
        {
            var text = string.Join(' ', notesTree.Elements<Presentation.Shape>()
                .Where(shape => shape.NonVisualShapeProperties?.ApplicationNonVisualDrawingProperties?.PlaceholderShape?.Type?.Value is not { } type || type == Presentation.PlaceholderValues.Body)
                .Select(shape => shape.TextBody is null ? string.Empty : TextOf(shape.TextBody).Replace('\n', ' '))
                .Where(note => note.Length > 0));
            if (text.Length > 0)
            {
                builder.Paragraph("Notes: " + text);
            }
        }
    }

    private async Task PictureAsync(ImagePart image, Presentation.Picture picture, DocumentBuilder builder, List<ImageAsset> images, ParseRequest request, CancellationToken cancellationToken)
    {
        byte[] bytes;
        using (var stream = image.GetStream())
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
        var id = string.Create(CultureInfo.InvariantCulture, $"img-{images.Count + 1}");
        var key = BlobKey.DocumentImage(request.Workspace, request.Document, ContentHash.OfBytes(bytes).ToHex(), extension);
        using (var content = new MemoryStream(bytes))
        {
            await blobs.PutAsync(key, content, new BlobPutOptions { ContentType = image.ContentType }, cancellationToken).ConfigureAwait(false);
        }

        var extent = picture.ShapeProperties?.Transform2D?.Extents;
        images.Add(new ImageAsset(id, key, image.ContentType, (int)((extent?.Cx?.Value ?? 0) / 9525), (int)((extent?.Cy?.Value ?? 0) / 9525)));
        var description = picture.NonVisualPictureProperties?.NonVisualDrawingProperties?.Description?.Value;
        builder.Add(order => new FigureBlock(id, string.IsNullOrWhiteSpace(description) ? null : description) { Order = order });
    }
}
