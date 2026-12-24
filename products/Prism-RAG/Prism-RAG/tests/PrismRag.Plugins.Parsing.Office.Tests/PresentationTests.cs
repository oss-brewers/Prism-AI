using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Conformance;
using PrismRag.Testing.Plugins;
using D = DocumentFormat.OpenXml.Drawing;
using P = DocumentFormat.OpenXml.Presentation;

namespace PrismRag.Plugins.Parsing.Office.Tests;

/// <summary>Presentations made in code, for what a fixture cannot pin down, such as the places of the shapes.</summary>
internal static class Slides
{
    // A 2 × 2 red PNG.
    public static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAACCAIAAAD91JpzAAAAFklEQVR4nGP8z8DAwMDAxMDAwMDAAAANHQEDasKb6QAAAABJRU5ErkJggg==");

    public static P.Shape Shape(string text, long x, long y, P.PlaceholderValues? placeholder = null)
    {
        var application = new P.ApplicationNonVisualDrawingProperties();
        if (placeholder is { } type)
        {
            application.AppendChild(new P.PlaceholderShape { Type = type });
        }

        return new P.Shape(
            new P.NonVisualShapeProperties(new P.NonVisualDrawingProperties { Id = 2, Name = "Shape" }, new P.NonVisualShapeDrawingProperties(), application),
            new P.ShapeProperties(new D.Transform2D(new D.Offset { X = x, Y = y }, new D.Extents { Cx = 914400, Cy = 457200 })),
            new P.TextBody(new OpenXmlElement[] { new D.BodyProperties() }.Concat(text.Split('\n').Select(line => new D.Paragraph(new D.Run(new D.Text(line)))))));
    }

    public static P.GraphicFrame Table(long x, long y, params string[][] rows) => new(
        new P.NonVisualGraphicFrameProperties(new P.NonVisualDrawingProperties { Id = 3, Name = "Table" }, new P.NonVisualGraphicFrameDrawingProperties(), new P.ApplicationNonVisualDrawingProperties()),
        new P.Transform(new D.Offset { X = x, Y = y }, new D.Extents { Cx = 914400, Cy = 914400 }),
        new D.Graphic(new D.GraphicData(new D.Table(new OpenXmlElement[] { new D.TableGrid() }.Concat(rows.Select(row => new D.TableRow(row.Select(cell => new D.TableCell(new D.TextBody(new D.BodyProperties(), new D.Paragraph(new D.Run(new D.Text(cell)))))))))))
        {
            Uri = "http://schemas.openxmlformats.org/drawingml/2006/table",
        }));

    public static P.GroupShape Group(long x, long y, params string[] texts) => new(
        new OpenXmlElement[]
        {
            new P.NonVisualGroupShapeProperties(new P.NonVisualDrawingProperties { Id = 4, Name = "Group" }, new P.NonVisualGroupShapeDrawingProperties(), new P.ApplicationNonVisualDrawingProperties()),
            new P.GroupShapeProperties(new D.TransformGroup(new D.Offset { X = x, Y = y }, new D.Extents { Cx = 914400, Cy = 914400 }, new D.ChildOffset { X = 0, Y = 0 }, new D.ChildExtents { Cx = 914400, Cy = 914400 })),
        }.Concat(texts.Select((text, index) => Shape(text, 0, index * 100))));

    /// <summary>A presentation of slides, each a list of what its tree holds (a picture is a <see cref="string"/> "picture:" and its description) and its notes.</summary>
    public static MemoryStream Presentation(params (OpenXmlElement[] Shapes, string? Notes, (long X, long Y, string Description)? Picture)[] slides)
    {
        var stream = new MemoryStream();
        using (var document = PresentationDocument.Create(stream, PresentationDocumentType.Presentation))
        {
            var part = document.AddPresentationPart();
            part.Presentation = new P.Presentation(new P.SlideIdList());
            uint id = 256;
            foreach (var (shapes, notes, picture) in slides)
            {
                var slidePart = part.AddNewPart<SlidePart>();
                var tree = new P.ShapeTree(new P.NonVisualGroupShapeProperties(new P.NonVisualDrawingProperties { Id = 1, Name = string.Empty }, new P.NonVisualGroupShapeDrawingProperties(), new P.ApplicationNonVisualDrawingProperties()), new P.GroupShapeProperties());
                foreach (var shape in shapes)
                {
                    tree.AppendChild(shape);
                }

                slidePart.Slide = new P.Slide(new P.CommonSlideData(tree));
                if (picture is { } placed)
                {
                    var image = slidePart.AddImagePart(ImagePartType.Png);
                    using (var png = new MemoryStream(Png))
                    {
                        image.FeedData(png);
                    }

                    tree.AppendChild(new P.Picture(
                        new P.NonVisualPictureProperties(new P.NonVisualDrawingProperties { Id = 9, Name = "Picture", Description = placed.Description }, new P.NonVisualPictureDrawingProperties(), new P.ApplicationNonVisualDrawingProperties()),
                        new P.BlipFill(new D.Blip { Embed = slidePart.GetIdOfPart(image) }, new D.Stretch(new D.FillRectangle())),
                        new P.ShapeProperties(new D.Transform2D(new D.Offset { X = placed.X, Y = placed.Y }, new D.Extents { Cx = 952500, Cy = 476250 }))));
                }

                if (notes is not null)
                {
                    var notesPart = slidePart.AddNewPart<NotesSlidePart>();
                    notesPart.NotesSlide = new P.NotesSlide(new P.CommonSlideData(new P.ShapeTree(
                        new P.NonVisualGroupShapeProperties(new P.NonVisualDrawingProperties { Id = 1, Name = string.Empty }, new P.NonVisualGroupShapeDrawingProperties(), new P.ApplicationNonVisualDrawingProperties()),
                        new P.GroupShapeProperties(),
                        Shape("Slide image", 0, 0, P.PlaceholderValues.SlideImage),
                        Shape(notes, 0, 100, P.PlaceholderValues.Body))));
                }

                part.Presentation.SlideIdList!.AppendChild(new P.SlideId { Id = id++, RelationshipId = part.GetIdOfPart(slidePart) });
            }
        }

        stream.Position = 0;
        return stream;
    }
}

public sealed class PptxFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = new PptxParser(new InMemoryBlobStore());

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = ParserFixtureFile.In(Office.Root, "*.pptx");

    public override IReadOnlyList<(string Extension, byte[] Content)> MalformedInputs { get; } = [("pptx", "not a presentation"u8.ToArray()), ("pptx", [0x50, 0x4B, 0x03, 0x04, 0, 0])];
}

[Trait("Category", "Conformance")]
public sealed class PptxParserConformance(PptxFixture fixture) : DocumentParserConformanceTests<PptxFixture>(fixture), IClassFixture<PptxFixture>;

[Trait("Category", "Unit")]
public sealed class PptxParserTests
{
    private readonly InMemoryBlobStore _blobs = new();

    [Fact]
    public async Task Each_slide__is_one_section_headed_by_its_number_and_title()
    {
        using var deck = Slides.Presentation(
            ([Slides.Shape("Welcome", 0, 0, P.PlaceholderValues.Title), Slides.Shape("Hello", 0, 1000)], null, null),
            ([Slides.Shape("Untitled body", 0, 1000)], null, null),
            ([Slides.Shape("Plan", 0, 0, P.PlaceholderValues.CenteredTitle)], null, null));

        var document = await Office.ParseAsync(new PptxParser(_blobs), deck, "pptx");

        document.Blocks.OfType<HeadingBlock>().Select(heading => (heading.Level, heading.Text)).Should().Equal((1, "Slide 1: Welcome"), (1, "Slide 2"), (1, "Slide 3: Plan"));
        document.Blocks.OfType<ParagraphBlock>().Select(paragraph => paragraph.Text).Should().Equal("Hello", "Untitled body");
        document.Info.PageCount.Should().Be(3);
    }

    [Fact]
    public async Task Notes__are_included_unless_the_option_turns_them_off()
    {
        using var deck = Slides.Presentation(([Slides.Shape("Results", 0, 0, P.PlaceholderValues.Title)], "Mention the\nsecond quarter", null));
        using var again = Slides.Presentation(([Slides.Shape("Results", 0, 0, P.PlaceholderValues.Title)], "Mention the second quarter", null));

        var included = await Office.ParseAsync(new PptxParser(_blobs), deck, "pptx");
        var excluded = await Office.ParseAsync(new PptxParser(_blobs), again, "pptx", new ParserOptions { Settings = JsonDocument.Parse("""{"notes":false}""").RootElement });

        included.Blocks.OfType<ParagraphBlock>().Select(paragraph => paragraph.Text).Should().Equal("Notes: Mention the second quarter");
        excluded.Blocks.OfType<ParagraphBlock>().Should().BeEmpty();
    }

    [Fact]
    public async Task A_table_on_a_slide__becomes_a_table_with_its_header()
    {
        using var deck = Slides.Presentation(([Slides.Table(0, 1000, ["Region", "Sales"], ["North", "12"], ["South"])], null, null));

        var document = await Office.ParseAsync(new PptxParser(_blobs), deck, "pptx");

        var table = document.Blocks.OfType<TableBlock>().Single();
        table.Cells.Should().Contain(new Abstractions.Documents.TableCell(0, 1, "Sales", IsHeader: true)).And.Contain(new Abstractions.Documents.TableCell(2, 1, string.Empty));
    }

    [Fact]
    public async Task Shapes__are_read_by_their_places_top_to_bottom_then_left_to_right_whatever_their_order_on_the_slide()
    {
        using var deck = Slides.Presentation((
            [
                Slides.Shape("Bottom", 0, 3000),
                Slides.Shape("Top right", 5000, 1000),
                Slides.Group(0, 2000, "Grouped one", "Grouped two"),
                Slides.Shape("Top left", 0, 1000),
                Slides.Shape("Title last in the tree", 0, 0, P.PlaceholderValues.Title),
            ],
            null,
            null));

        var document = await Office.ParseAsync(new PptxParser(_blobs), deck, "pptx");

        document.Blocks.OfType<HeadingBlock>().Single().Text.Should().Be("Slide 1: Title last in the tree");
        document.Blocks.OfType<ParagraphBlock>().Select(paragraph => paragraph.Text).Should().Equal("Top left", "Top right", "Grouped one", "Grouped two", "Bottom");
    }

    [Fact]
    public async Task Pictures__are_stored_as_images_in_their_places()
    {
        using var deck = Slides.Presentation(([Slides.Shape("Above", 0, 0), Slides.Shape("Below", 0, 5000)], null, (0, 2000, "A red square")));

        var document = await Office.ParseAsync(new PptxParser(_blobs), deck, "pptx");

        var figure = document.Blocks.OfType<FigureBlock>().Single();
        figure.Caption.Should().Be("A red square");
        document.Blocks.Select(block => block.GetType().Name).Should().Equal(nameof(HeadingBlock), nameof(ParagraphBlock), nameof(FigureBlock), nameof(ParagraphBlock));
        var image = document.Images.Single();
        (image.Id, image.MediaType, image.Width, image.Height).Should().Be((figure.ImageId, "image/png", 100, 50));
        (await _blobs.HeadAsync(image.Key, TestContext.Current.CancellationToken)).Should().NotBeNull();
    }

    [Fact]
    public async Task A_package_without_a_presentation__is_refused()
    {
        using var stream = new MemoryStream();
        using (var package = System.IO.Packaging.Package.Open(stream, FileMode.Create))
        {
            package.CreatePart(new Uri("/empty.xml", UriKind.Relative), "application/xml");
        }

        stream.Position = 0;

        var act = () => Office.ParseAsync(new PptxParser(_blobs), stream, "pptx");

        await act.Should().ThrowAsync<PermanentPortException>();
    }

    [Theory]
    [InlineData(1, null, "Slide 1")]
    [InlineData(2, "  ", "Slide 2")]
    [InlineData(3, " Plan ", "Slide 3: Plan")]
    public void Slide_heading__names_the_number_and_the_title(int number, string? title, string expected) =>
        PptxParser.SlideHeading(number, title).Should().Be(expected);
}
