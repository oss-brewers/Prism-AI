using System.Text.Json;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Plugins;
using SheetText = DocumentFormat.OpenXml.Spreadsheet.Text;
using TableCell = PrismRag.Abstractions.Documents.TableCell;

namespace PrismRag.Plugins.Parsing.Office.Tests;

internal static class Office
{
    public const string Root = "tests/PrismRag.Plugins.Parsing.Office.Tests/Fixtures";

    public static ParserOptions Records { get; } = new() { Settings = JsonDocument.Parse("""{"mode":"records"}""").RootElement };

    public static async Task<ParsedDocument> ParseAsync(IDocumentParser parser, Stream content, string extension, ParserOptions? options = null, WorkspaceId? workspace = null, DocumentId? document = null)
    {
        var request = new ParseRequest
        {
            Workspace = workspace ?? WorkspaceId.New(),
            Document = document ?? DocumentId.New(),
            File = new SourceFileInfo($"file.{extension}", extension, content.CanSeek ? content.Length : 0),
            Content = content,
            Options = options ?? new ParserOptions(),
        };
        return await parser.ParseAsync(request, new Progress<StageProgress>(), TestContext.Current.CancellationToken);
    }

    public static async Task<ParsedDocument> ParseFixtureAsync(IDocumentParser parser, string name, ParserOptions? options = null)
    {
        await using var content = File.OpenRead(SolutionRoot.Combine($"{Root}/{name}"));
        return await ParseAsync(parser, content, Path.GetExtension(name).TrimStart('.'), options);
    }

    /// <summary>A workbook made in code, for what a fixture written by another tool cannot hold, such as a formula's cached value.</summary>
    public static MemoryStream Workbook(Action<SheetData> fill, Action<Worksheet>? finish = null)
    {
        var stream = new MemoryStream();
        using (var workbook = SpreadsheetDocument.Create(stream, SpreadsheetDocumentType.Workbook))
        {
            var part = workbook.AddWorkbookPart();
            part.Workbook = new Workbook();
            var sheetPart = part.AddNewPart<WorksheetPart>();
            var data = new SheetData();
            fill(data);
            sheetPart.Worksheet = new Worksheet(data);
            finish?.Invoke(sheetPart.Worksheet);
            part.Workbook.AppendChild(new Sheets(new Sheet { Id = part.GetIdOfPart(sheetPart), SheetId = 1, Name = "Made" }));
        }

        stream.Position = 0;
        return stream;
    }
}

public sealed class DocxFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = new DocxParser(new InMemoryBlobStore());

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = ParserFixtureFile.In(Office.Root, "*.docx");

    public override IReadOnlyList<(string Extension, byte[] Content)> MalformedInputs { get; } = [("docx", "not a zip archive"u8.ToArray()), ("docx", [0x50, 0x4B, 0x03, 0x04, 0, 0])];
}

public sealed class XlsxFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = new XlsxParser();

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = ParserFixtureFile.In(Office.Root, "*.xlsx");

    public override IReadOnlyList<(string Extension, byte[] Content)> MalformedInputs { get; } = [("xlsx", "not a workbook"u8.ToArray())];
}

[Trait("Category", "Conformance")]
public sealed class DocxParserConformance(DocxFixture fixture) : DocumentParserConformanceTests<DocxFixture>(fixture), IClassFixture<DocxFixture>;

[Trait("Category", "Conformance")]
public sealed class XlsxParserConformance(XlsxFixture fixture) : DocumentParserConformanceTests<XlsxFixture>(fixture), IClassFixture<XlsxFixture>;

[Trait("Category", "Unit")]
public sealed class DocxParserTests
{
    private readonly InMemoryBlobStore _blobs = new();

    [Fact]
    public async Task Headings__take_their_level_from_the_paragraph_styles()
    {
        var document = await Office.ParseFixtureAsync(new DocxParser(_blobs), "headings-and-lists.docx");

        document.Blocks.OfType<HeadingBlock>().Select(heading => (heading.Level, heading.Text)).Should().Equal((1, "Energy guide"), (1, "Sources"), (2, "Steps"));
        document.Info.Title.Should().Be("Energy guide");
        document.Info.Author.Should().Be("Ada Lovelace");
    }

    [Fact]
    public async Task Numbered_and_bulleted_lists__keep_their_depth()
    {
        var document = await Office.ParseFixtureAsync(new DocxParser(_blobs), "headings-and-lists.docx");

        document.Blocks.OfType<ListItemBlock>().Select(item => (item.Depth, item.Ordered, item.Text))
            .Should().Equal((0, false, "Solar"), (1, false, "Rooftop panels"), (0, false, "Wind"), (0, true, "Clean the panel"), (0, true, "Check the inverter"));
    }

    [Fact]
    public async Task Merged_table_cells__keep_their_spans()
    {
        var document = await Office.ParseFixtureAsync(new DocxParser(_blobs), "merged-table.docx");

        var table = document.Blocks.OfType<TableBlock>().Single();
        table.Cells.Should().Contain(new TableCell(0, 0, "Product", 1, 2)).And.Contain(new TableCell(1, 0, "Panel", 2, 1)).And.Contain(new TableCell(2, 1, "Large"));
        table.Cells.Should().NotContain(cell => cell.Row == 2 && cell.Column == 0, "the merged continuation is the cell above");
        table.Html.Should().Contain("<td colspan=\"2\">Product</td>").And.Contain("<td rowspan=\"2\">Panel</td>");
    }

    [Fact]
    public async Task Images__are_stored_and_placed_as_figures_with_ids()
    {
        var workspace = WorkspaceId.New();
        var documentId = DocumentId.New();
        await using var content = File.OpenRead(SolutionRoot.Combine($"{Office.Root}/image-header-footer.docx"));

        var document = await Office.ParseAsync(new DocxParser(_blobs), content, "docx", workspace: workspace, document: documentId);

        var image = document.Images.Should().ContainSingle().Subject;
        image.Id.Should().Be("img-1");
        image.MediaType.Should().Be("image/png");
        image.Width.Should().Be(96);
        image.Key.Value.Should().StartWith($"ws/{workspace}/doc/{documentId}/img/").And.EndWith(".png");
        (await _blobs.HeadAsync(image.Key, TestContext.Current.CancellationToken)).Should().NotBeNull();
        document.Blocks.OfType<FigureBlock>().Should().ContainSingle().Which.ImageId.Should().Be("img-1");
    }

    [Fact]
    public async Task Headers_and_footers__are_removed__unless_the_options_keep_them()
    {
        var removed = await Office.ParseFixtureAsync(new DocxParser(_blobs), "image-header-footer.docx");
        var kept = await Office.ParseFixtureAsync(new DocxParser(_blobs), "image-header-footer.docx", new ParserOptions { RemoveHeadersAndFooters = false });

        removed.Blocks.OfType<HeaderFooterBlock>().Should().BeEmpty();
        kept.Blocks.OfType<HeaderFooterBlock>().Select(block => (block.IsHeader, block.Text)).Should().Equal((true, "Quarterly report"), (false, "Page footer"));
        kept.Blocks[0].Should().BeOfType<HeaderFooterBlock>();
        kept.Blocks[^1].Should().BeOfType<HeaderFooterBlock>();
    }

    [Fact]
    public void Only_docx_files_within_the_size_limit__are_read()
    {
        var parser = new DocxParser(_blobs);

        parser.CanParse(new SourceFileInfo("a.docx", "docx", 10), new ParserOptions()).Should().BeTrue();
        parser.CanParse(new SourceFileInfo("a.doc", "doc", 10), new ParserOptions()).Should().BeFalse();
        parser.CanParse(new SourceFileInfo("a.docx", "docx", DocxParser.MaximumBytes + 1), new ParserOptions()).Should().BeFalse();
        new ParsingOfficePlugin().Manifest.Id.Should().Be(ParsingOfficePlugin.PluginId);
    }
}

[Trait("Category", "Unit")]
public sealed class XlsxParserTests
{
    [Fact]
    public async Task Merged_header_cells__are_repeated_in_each_column_they_cover()
    {
        var document = await Office.ParseFixtureAsync(new XlsxParser(), "merged-header.xlsx");

        var table = document.Blocks.OfType<TableBlock>().Single();
        table.Cells.Where(cell => cell.Row == 0).Select(cell => cell.Text).Should().Equal("Region", "Revenue", "Revenue");
    }

    [Fact]
    public async Task Every_sheet__is_read_in_order_with_its_name()
    {
        var document = await Office.ParseFixtureAsync(new XlsxParser(), "two-sheets.xlsx", Office.Records);

        document.Blocks.OfType<HeadingBlock>().Select(heading => heading.Text).Should().Equal("Summary", "Details");
        document.Blocks.OfType<RecordBlock>().Select(record => record.Fields.GetValueOrDefault("Item") ?? record.Fields.GetValueOrDefault("column1"))
            .Should().Equal("Total", "Panels", "Inverters", null, null, "After a gap");
    }

    [Fact]
    public async Task A_formula__gives_its_cached_value__and_text_and_booleans_their_values()
    {
        await using var workbook = Office.Workbook(data =>
        {
            data.AppendChild(new Row(
                new Cell { CellReference = "A1", DataType = CellValues.InlineString, InlineString = new InlineString(new SheetText("Total")) },
                new Cell { CellReference = "C1", CellFormula = new CellFormula("SUM(1,2)"), CellValue = new CellValue("3") },
                new Cell { CellReference = "D1", DataType = CellValues.Boolean, CellValue = new CellValue("1") }));
        });

        var document = await Office.ParseAsync(new XlsxParser(), workbook, "xlsx");

        document.Blocks.OfType<TableBlock>().Single().Cells.Select(cell => cell.Text).Should().Equal("Total", string.Empty, "3", "TRUE");
    }

    [Theory]
    [InlineData("A1", 0)]
    [InlineData("Z9", 25)]
    [InlineData("AA10", 26)]
    [InlineData("BC3", 54)]
    public void A_cell_reference__names_its_column(string reference, int column) => XlsxParser.Column(reference).Should().Be(column);

    [Fact]
    public async Task A_100_000_row_sheet__is_streamed_within_its_memory_bound()
    {
        const int Rows = 100_000;
        await using var workbook = LargeWorkbook(Rows);
        workbook.Position = 0;
        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
        var before = GC.GetTotalMemory(forceFullCollection: true);
        long peak = before;
        using var sampling = new CancellationTokenSource();
        var sampler = Task.Run(async () =>
        {
            while (!sampling.IsCancellationRequested)
            {
                peak = Math.Max(peak, GC.GetTotalMemory(forceFullCollection: false));
                await Task.Delay(10, CancellationToken.None);
            }
        }, CancellationToken.None);

        var parsed = await Office.ParseAsync(new XlsxParser(), workbook, "xlsx", Office.Records);
        await sampling.CancelAsync();
        await sampler;

        parsed.Blocks.OfType<RecordBlock>().Should().HaveCount(Rows);
        (peak - before).Should().BeLessThan(MemoryBound, "the sheet is read by a streaming reader, not as a DOM");
    }

    /// <summary>A workbook of one sheet with a row of a number and a text per row, written by a streaming writer.</summary>
    private static MemoryStream LargeWorkbook(int rows)
    {
        var workbook = new MemoryStream();
        using (var document = SpreadsheetDocument.Create(workbook, SpreadsheetDocumentType.Workbook))
        {
            var part = document.AddWorkbookPart();
            part.Workbook = new Workbook();
            var sheetPart = part.AddNewPart<WorksheetPart>();
            using (var writer = OpenXmlWriter.Create(sheetPart))
            {
                writer.WriteStartElement(new Worksheet());
                writer.WriteStartElement(new SheetData());
                for (var row = 1; row <= rows; row++)
                {
                    writer.WriteStartElement(new Row { RowIndex = (uint)row });
                    writer.WriteElement(new Cell { CellReference = $"A{row}", CellValue = new CellValue(row) });
                    writer.WriteElement(new Cell { CellReference = $"B{row}", DataType = CellValues.InlineString, InlineString = new InlineString(new SheetText($"item {row}")) });
                    writer.WriteEndElement();
                }

                writer.WriteEndElement();
                writer.WriteEndElement();
            }

            part.Workbook.AppendChild(new Sheets(new Sheet { Id = part.GetIdOfPart(sheetPart), SheetId = 1, Name = "Large" }));
        }

        return workbook;
    }

    /// <summary>The bound of the large-sheet case: the records themselves take about a third of it.</summary>
    private const long MemoryBound = 384L * 1024 * 1024;

    [Fact]
    public async Task An_empty_workbook__has_its_sheet_heading_only__and_xlsm_is_read_too()
    {
        await using var workbook = Office.Workbook(_ => { });

        var document = await Office.ParseAsync(new XlsxParser(), workbook, "xlsx");

        document.Blocks.Should().ContainSingle().Which.Should().BeOfType<HeadingBlock>();
        new XlsxParser().CanParse(new SourceFileInfo("macro.xlsm", "xlsm", 10), new ParserOptions()).Should().BeTrue();
    }

    [Fact]
    public async Task A_document_that_is_not_an_office_file__is_refused()
    {
        await using var junk = new MemoryStream("plain text"u8.ToArray());

        var act = () => Office.ParseAsync(new XlsxParser(), junk, "xlsx");

        await act.Should().ThrowAsync<PermanentPortException>();
    }
}
