using System.Globalization;
using System.Text;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Prism.Studio.Nodes.Types;
using UglyToad.PdfPig;
using Word = DocumentFormat.OpenXml.Wordprocessing;

namespace Prism.Studio.Nodes.Tests.Types;

/// <summary>The files of the document generator (FR-AGT-028), read back with the libraries their readers use.</summary>
[Trait("Category", "Unit")]
public sealed class DocumentWriterTests
{
    private static MemoryStream Open(GeneratedDocument document) => new(document.Content.ToArray());

    private static List<string> PdfLines(string content)
    {
        using var pdf = PdfDocument.Open(Open(DocumentWriters.Write("pdf", "p", content)));
        return [.. pdf.GetPages().SelectMany(page => page.GetWords().GroupBy(word => Math.Round(word.BoundingBox.Bottom / 14)).OrderByDescending(line => line.Key).Select(line => string.Join(' ', line.OrderBy(word => word.BoundingBox.Left).Select(word => word.Text))))];
    }

    private static List<List<Cell>> Sheet(string content, IReadOnlyList<IReadOnlyList<string>>? rows = null)
    {
        using var book = SpreadsheetDocument.Open(Open(DocumentWriters.Write("xlsx", "x", content, rows)), isEditable: false);
        var sheet = book.WorkbookPart!.Workbook!.GetFirstChild<Sheets>()!.Elements<Sheet>().Single();
        sheet.Name!.Value.Should().Be("Sheet1");
        var found = ((WorksheetPart)book.WorkbookPart.GetPartById(sheet.Id!)).Worksheet!.GetFirstChild<SheetData>()!.Elements<Row>().ToList();
        found.Select(row => row.RowIndex!.Value).Should().Equal(Enumerable.Range(1, found.Count).Select(index => (uint)index));
        return [.. found.Select(row => row.Elements<Cell>().Select(cell => (Cell)cell.CloneNode(true)).ToList())];
    }

    [Theory]
    [InlineData("txt", "report.txt", "text/plain")]
    [InlineData("markdown", "report.md", "text/markdown")]
    [InlineData("html", "report.html", "text/html")]
    [InlineData("docx", "report.docx", "application/vnd.openxmlformats-officedocument.wordprocessingml.document")]
    [InlineData("xlsx", "report.xlsx", "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet")]
    [InlineData("pdf", "report.pdf", "application/pdf")]
    public void Each_format__has_its_extension_and_media_type(string format, string name, string mediaType)
    {
        var document = DocumentWriters.Write(format, "report", "text");

        (document.Name, document.MediaType).Should().Be((name, mediaType));
        DocumentWriters.Formats.Should().HaveCount(6).And.Contain(format);
    }

    [Fact]
    public void Another_format__is_refused_with_the_ones_there_are()
    {
        FluentActions.Invoking(() => DocumentWriters.Write("odt", "p", "text")).Should().Throw<ArgumentOutOfRangeException>().WithMessage("The format is one of pdf, docx, xlsx, html, markdown, txt.*");
    }

    [Fact]
    public void A_file_name__keeps_letters_digits_dashes_and_spaces__and_a_hundred_characters()
    {
        DocumentWriters.Write("txt", " Leave_policy-2026 v2 ", "x").Name.Should().Be("Leave_policy-2026 v2.txt");
        DocumentWriters.Write("txt", new string('n', 100), "x").Name.Should().Be(new string('n', 100) + ".txt");
        DocumentWriters.Write("txt", new string('n', 101), "x").Name.Should().Be(new string('n', 100) + ".txt");
    }

    [Fact]
    public void Word__has_a_paragraph_a_line__and_headings_by_their_level()
    {
        using var word = WordprocessingDocument.Open(Open(DocumentWriters.Write("docx", "w", "# One\r\nplain  text\n###### Six\n####### Seven\n#tag\n#")), isEditable: false);
        var paragraphs = word.MainDocumentPart!.Document!.Body!.Elements<Word.Paragraph>().ToList();

        paragraphs.Select(paragraph => paragraph.InnerText).Should().Equal("One", "plain  text", "Six", "####### Seven", "#tag", "#");
        paragraphs.Select(paragraph => paragraph.Descendants<Word.Bold>().Any()).Should().Equal(true, false, true, false, false, false);
        paragraphs.Select(paragraph => paragraph.Descendants<Word.FontSize>().SingleOrDefault()?.Val?.Value).Should().Equal("32", null, "12", null, null, null);
        paragraphs[1].Descendants<Word.Text>().Single().Space!.Value.Should().Be(DocumentFormat.OpenXml.SpaceProcessingModeValues.Preserve);
    }

    [Theory]
    [InlineData("25", true)]
    [InlineData("-3.50", true)]
    [InlineData("0", true)]
    [InlineData("0.5", true)]
    [InlineData("123456789012345", true)]
    [InlineData("1234567890123456", false)]
    [InlineData("007", false)]
    [InlineData("+441234567", false)]
    [InlineData("1e5", false)]
    [InlineData(" 5", false)]
    [InlineData("NaN", false)]
    [InlineData("-", false)]
    [InlineData("", false)]
    public void A_sheet__has_a_number_only_where_nothing_of_the_text_is_lost(string value, bool number)
    {
        var cell = Sheet(string.Empty, [[value]]).Single().Single();

        cell.DataType!.Value.Should().Be(number ? CellValues.Number : CellValues.InlineString);
        if (number)
        {
            double.Parse(cell.CellValue!.Text, CultureInfo.InvariantCulture).Should().Be(double.Parse(value, CultureInfo.InvariantCulture));
        }
        else
        {
            cell.InlineString!.InnerText.Should().Be(value);
        }
    }

    [Fact]
    public void A_value_without_end__is_text()
    {
        var value = double.PositiveInfinity.ToString(CultureInfo.InvariantCulture);

        Sheet(string.Empty, [[value]]).Single().Single().DataType!.Value.Should().Be(CellValues.InlineString);
    }

    [Fact]
    public void A_sheet_without_rows__has_the_lines_of_the_content()
    {
        Sheet("one\r\n2\nthree").Select(row => row.Single().InnerText).Should().Equal("one", "2", "three");
    }

    [Fact]
    public void Pdf__sets_every_line__wraps_at_a_word_or_at_ninety_characters__and_starts_a_page_after_fifty_six_lines()
    {
        var words = string.Join(' ', Enumerable.Repeat("word", 30));
        var lines = PdfLines($"{new string('a', 90)}\r\n{words}\n{new string('b', 200)}\nlast");

        lines.Should().Equal(
            new string('a', 90),
            string.Join(' ', Enumerable.Repeat("word", 18)),
            string.Join(' ', Enumerable.Repeat("word", 12)),
            new string('b', 90), new string('b', 90), new string('b', 20),
            "last");
        using var long_ = PdfDocument.Open(Open(DocumentWriters.Write("pdf", "p", string.Join('\n', Enumerable.Range(1, 57)))));
        long_.NumberOfPages.Should().Be(2);
        long_.GetPage(2).Text.Should().Be("57");
    }

    [Fact]
    public void Pdf__keeps_what_its_font_can_show__and_marks_what_it_cannot()
    {
        PdfLines("(a) b\\c ~ café ÿ 5£ 你Ā \u0007x").Should().Equal("(a) b\\c ~ café ÿ 5£ ?? ?x");
    }

    [Fact]
    public void Pdf__has_a_table_of_where_its_objects_are__that_is_right()
    {
        var text = Encoding.Latin1.GetString(DocumentWriters.Write("pdf", "p", "one\ntwo").Content.Span);
        var table = text[(text.LastIndexOf("xref\n0 ", text.LastIndexOf("trailer", StringComparison.Ordinal), StringComparison.Ordinal) + 5)..].Split('\n');

        table[0].Should().Be("0 6");
        table[1].Should().Be("0000000000 65535 f ");
        for (var number = 1; number <= 5; number++)
        {
            table[number + 1].Should().HaveLength(19).And.EndWith(" 00000 n ");
            text[int.Parse(table[number + 1][..10], CultureInfo.InvariantCulture)..].Should().StartWith($"{number} 0 obj\n");
        }

        text[int.Parse(text.Split("startxref\n")[1].Split('\n')[0], CultureInfo.InvariantCulture)..].Should().StartWith("xref\n");
    }
}
