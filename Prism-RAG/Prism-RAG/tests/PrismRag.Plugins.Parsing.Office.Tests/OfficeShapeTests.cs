using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Wordprocessing;
using PrismRag.Abstractions.Documents;
using PrismRag.Testing.Plugins;
using Sheet = DocumentFormat.OpenXml.Spreadsheet;
using WordCell = DocumentFormat.OpenXml.Wordprocessing.TableCell;
using WordText = DocumentFormat.OpenXml.Wordprocessing.Text;

namespace PrismRag.Plugins.Parsing.Office.Tests;

/// <summary>Documents made in code with the shapes the fixtures written by other tools do not have.</summary>
[Trait("Category", "Unit")]
public sealed class OfficeShapeTests
{
    private static MemoryStream Word(Action<MainDocumentPart> fill)
    {
        var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            var main = document.AddMainDocumentPart();
            main.Document = new Document(new Body());
            fill(main);
        }

        stream.Position = 0;
        return stream;
    }

    private static Paragraph Para(string text, ParagraphProperties? properties = null) => new(properties ?? new ParagraphProperties(), new Run(new WordText(text)));

    [Fact]
    public async Task Outline_levels__content_controls__numbering_formats_and_header_rows__are_read()
    {
        await using var word = Word(main =>
        {
            var styles = main.AddNewPart<StyleDefinitionsPart>();
            styles.Styles = new Styles(
                new Style(new StyleName { Val = "Title" }) { StyleId = "Title", Type = StyleValues.Paragraph },
                new Style(new StyleName { Val = "Chapter" }, new StyleParagraphProperties(new OutlineLevel { Val = 1 })) { StyleId = "Chapter", Type = StyleValues.Paragraph },
                new Style(new StyleName { Val = "Sub chapter" }, new BasedOn { Val = "Chapter" }) { StyleId = "Sub", Type = StyleValues.Paragraph },
                new Style(new StyleName { Val = "List Number 3" }, new StyleParagraphProperties(new NumberingProperties(new NumberingId { Val = 2 }))) { StyleId = "Numbered", Type = StyleValues.Paragraph });
            var numbering = main.AddNewPart<NumberingDefinitionsPart>();
            numbering.Numbering = new Numbering(
                new AbstractNum(new Level(new NumberingFormat { Val = NumberFormatValues.Decimal }) { LevelIndex = 0 }, new Level(new NumberingFormat { Val = NumberFormatValues.Decimal }) { LevelIndex = 2 }) { AbstractNumberId = 1 },
                new AbstractNum(new Level(new NumberingFormat { Val = NumberFormatValues.None }) { LevelIndex = 0 }) { AbstractNumberId = 2 },
                new NumberingInstance(new AbstractNumId { Val = 1 }) { NumberID = 2 },
                new NumberingInstance(new AbstractNumId { Val = 2 }) { NumberID = 3 });
            var body = main.Document!.Body!;
            body.Append(
                Para("The title", new ParagraphProperties(new ParagraphStyleId { Val = "Title" })),
                Para("Direct outline", new ParagraphProperties(new OutlineLevel { Val = 2 })),
                Para("Inherited level", new ParagraphProperties(new ParagraphStyleId { Val = "Sub" })),
                Para("Numbered by style", new ParagraphProperties(new ParagraphStyleId { Val = "Numbered" })),
                Para("No format", new ParagraphProperties(new NumberingProperties(new NumberingLevelReference { Val = 0 }, new NumberingId { Val = 3 }))),
                Para("Not a list", new ParagraphProperties(new NumberingProperties(new NumberingId { Val = 0 }))),
                new SdtBlock(new SdtContentBlock(Para("Inside a content control"))),
                new Paragraph(new Run(new WordText("Tab"), new TabChar(), new WordText("and"), new Break(), new WordText("break"))),
                Para(string.Empty),
                new Table(
                    new TableRow(new TableRowProperties(new TableHeader()), new WordCell(Para("Head"))),
                    new TableRow(new WordCell(new TableCellProperties(new VerticalMerge()), Para("Orphan continuation")))));
        });

        var document = await Office.ParseAsync(new DocxParser(new InMemoryBlobStore()), word, "docx");

        document.Blocks.OfType<HeadingBlock>().Select(heading => (heading.Level, heading.Text)).Should().Equal((1, "The title"), (3, "Direct outline"), (2, "Inherited level"));
        document.Blocks.OfType<ListItemBlock>().Select(item => (item.Depth, item.Ordered, item.Text)).Should().Equal((2, true, "Numbered by style"), (0, false, "No format"));
        document.Blocks.OfType<ParagraphBlock>().Select(paragraph => paragraph.Text).Should().Equal("Not a list", "Inside a content control", "Tab and break");
        var table = document.Blocks.OfType<TableBlock>().Single();
        table.Cells.Select(cell => (cell.Text, cell.IsHeader)).Should().Equal(("Head", true), ("Orphan continuation", false));
        table.Html.Should().StartWith("<table><tr><th>Head</th></tr>");
    }

    [Fact]
    public async Task A_word_document_without_a_body__is_refused()
    {
        var stream = new MemoryStream();
        using (var document = WordprocessingDocument.Create(stream, DocumentFormat.OpenXml.WordprocessingDocumentType.Document))
        {
            document.AddMainDocumentPart().Document = new Document();
        }

        stream.Position = 0;
        var act = () => Office.ParseAsync(new DocxParser(new InMemoryBlobStore()), stream, "docx");

        await act.Should().ThrowAsync<Abstractions.Errors.PermanentPortException>().WithMessage("*no body*");
        await stream.DisposeAsync();
    }

    [Fact]
    public async Task Rows_and_cells_without_references__odd_merges__and_trailing_empty_rows__are_read()
    {
        await using var workbook = Office.Workbook(data =>
        {
            data.Append(
                new Sheet.Row(new Sheet.Cell { CellValue = new Sheet.CellValue("a") }, new Sheet.Cell { DataType = Sheet.CellValues.SharedString, CellValue = new Sheet.CellValue("99") }),
                new Sheet.Row(new Sheet.Cell { CellReference = "B2", DataType = Sheet.CellValues.Boolean, CellValue = new Sheet.CellValue("0") }),
                new Sheet.Row(new Sheet.Cell { CellReference = "A3" }) { RowIndex = 3 },
                new Sheet.Row() { RowIndex = 5 });
        }, worksheet => worksheet.Append(new Sheet.MergeCells(new Sheet.MergeCell { Reference = "D9:E9" }, new Sheet.MergeCell { Reference = "A1:A2" }, new Sheet.MergeCell { Reference = "bad" })));

        var document = await Office.ParseAsync(new XlsxParser(), workbook, "xlsx");

        var table = document.Blocks.OfType<TableBlock>().Single();
        table.Cells.Select(cell => (cell.Row, cell.Column, cell.Text)).Should().Equal((0, 0, "a"), (0, 1, string.Empty), (1, 0, "a"), (1, 1, "FALSE"));
    }
}
