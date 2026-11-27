using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Parsing.Text.Tests;

internal static class Fixtures
{
    public const string Root = "tests/PrismRag.Plugins.Parsing.Text.Tests/Fixtures";

    public static ParserOptions Records { get; } = new() { Settings = JsonDocument.Parse("""{"mode":"records"}""").RootElement };

    public static Task<ParsedDocument> ParseAsync(IDocumentParser parser, string text, string extension, ParserOptions? options = null) =>
        ParseAsync(parser, Encoding.UTF8.GetBytes(text), extension, options);

    public static async Task<ParsedDocument> ParseAsync(IDocumentParser parser, byte[] bytes, string extension, ParserOptions? options = null)
    {
        using var content = new MemoryStream(bytes);
        var request = new ParseRequest
        {
            Workspace = WorkspaceId.New(),
            Document = DocumentId.New(),
            File = new SourceFileInfo($"file.{extension}", extension, bytes.Length),
            Content = content,
            Options = options ?? new ParserOptions(),
        };
        return await parser.ParseAsync(request, new Progress<StageProgress>(), TestContext.Current.CancellationToken);
    }
}

public sealed class PlainTextFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = new PlainTextParser();

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = [.. ParserFixtureFile.In($"{Fixtures.Root}/Text", "*.txt"), .. ParserFixtureFile.In($"{Fixtures.Root}/Text", "*.log")];
}

public sealed class MarkdownFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = new MarkdownParser();

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = ParserFixtureFile.In($"{Fixtures.Root}/Markdown", "*.md");
}

public sealed class JsonFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = new JsonParser();

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = ParserFixtureFile.In($"{Fixtures.Root}/Json", "*.json");

    public override IReadOnlyList<(string Extension, byte[] Content)> MalformedInputs { get; } = [("json", "{\"a\": "u8.ToArray()), ("json", "not json"u8.ToArray())];
}

public sealed class XmlFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = new XmlParser();

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = ParserFixtureFile.In($"{Fixtures.Root}/Xml", "*.xml");

    public override IReadOnlyList<(string Extension, byte[] Content)> MalformedInputs { get; } =
        [("xml", "<a><b></a>"u8.ToArray()), ("xml", "<!DOCTYPE a [<!ENTITY x SYSTEM \"file:///etc/passwd\">]><a>&x;</a>"u8.ToArray())];
}

public sealed class CsvFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = new CsvParser();

    public override IReadOnlyList<ParserFixtureFile> Files { get; } =
    [
        .. ParserFixtureFile.In($"{Fixtures.Root}/Csv", "*.csv").Where(file => file.Name != "records.csv"),
        .. ParserFixtureFile.In($"{Fixtures.Root}/Csv", "records.csv", Fixtures.Records),
        .. ParserFixtureFile.In($"{Fixtures.Root}/Csv", "*.tsv"),
    ];

    public override IReadOnlyList<(string Extension, byte[] Content)> MalformedInputs { get; } = [("csv", "a,b\n\"unclosed,c\nd,e\n"u8.ToArray())];
}

[Trait("Category", "Conformance")]
public sealed class PlainTextParserConformance(PlainTextFixture fixture) : DocumentParserConformanceTests<PlainTextFixture>(fixture), IClassFixture<PlainTextFixture>;

[Trait("Category", "Conformance")]
public sealed class MarkdownParserConformance(MarkdownFixture fixture) : DocumentParserConformanceTests<MarkdownFixture>(fixture), IClassFixture<MarkdownFixture>;

[Trait("Category", "Conformance")]
public sealed class JsonParserConformance(JsonFixture fixture) : DocumentParserConformanceTests<JsonFixture>(fixture), IClassFixture<JsonFixture>;

[Trait("Category", "Conformance")]
public sealed class XmlParserConformance(XmlFixture fixture) : DocumentParserConformanceTests<XmlFixture>(fixture), IClassFixture<XmlFixture>;

[Trait("Category", "Conformance")]
public sealed class CsvParserConformance(CsvFixture fixture) : DocumentParserConformanceTests<CsvFixture>(fixture), IClassFixture<CsvFixture>;

[Trait("Category", "Unit")]
public sealed class CharsetTests
{
    [Theory]
    [InlineData("utf8-bom.txt", "Größe café 日本")]
    [InlineData("utf8.txt", "Größe café 日本")]
    [InlineData("utf16le.txt", "Größe café 日本")]
    [InlineData("utf16be.txt", "Größe café 日本")]
    [InlineData("windows1252.txt", "Die Größe der Straße, ein Café")]
    [InlineData("shift-jis.txt", "日本語の文章です。")]
    public void Each_encoding__decodes_to_the_same_text(string file, string expected)
    {
        var bytes = File.ReadAllBytes(SolutionRoot.Combine($"{Fixtures.Root}/Charset/{file}"));

        TextDecoder.Decode(bytes).Text.Should().StartWith(expected);
    }
}

[Trait("Category", "Unit")]
public sealed class MarkdownParserTests
{
    [Fact]
    public async Task Nested_lists__keep_their_depth_and_kind()
    {
        var document = await Fixtures.ParseAsync(new MarkdownParser(), "- a\n  - b\n    - c\n- d\n\n1. one\n2. two\n", "md");

        document.Blocks.OfType<ListItemBlock>().Select(item => (item.Depth, item.Ordered, item.Text)).Should().Equal((0, false, "a"), (1, false, "b"), (2, false, "c"), (0, false, "d"), (0, true, "one"), (0, true, "two"));
    }

    [Fact]
    public async Task Fenced_code__is_kept_whole_with_its_language()
    {
        var document = await Fixtures.ParseAsync(new MarkdownParser(), "```python\nprint(1)\n\nprint(2)\n```\n", "md");

        document.Blocks.OfType<CodeBlock>().Should().ContainSingle().Which.Should().Be(new CodeBlock("python", "print(1)\n\nprint(2)") { Order = 0 });
    }

    [Fact]
    public async Task A_table__becomes_a_table_block_with_its_header_cells()
    {
        var document = await Fixtures.ParseAsync(new MarkdownParser(), "| a | b |\n|---|---|\n| 1 | <2> |\n", "md");

        var table = document.Blocks.OfType<TableBlock>().Should().ContainSingle().Subject;
        table.Cells.Should().HaveCount(4);
        table.Cells.Where(cell => cell.IsHeader).Select(cell => cell.Text).Should().Equal("a", "b");
        table.Html.Should().Be("<table><tr><th>a</th><th>b</th></tr><tr><td>1</td><td>&lt;2&gt;</td></tr></table>");
    }

    [Fact]
    public async Task Front_matter__gives_the_title_author_and_language()
    {
        var document = await Fixtures.ParseAsync(new MarkdownParser(), "---\ntitle: Report\nauthor: 'Ada'\nlanguage: de\nignored line\nother: x\n---\nText\n", "md");

        document.Info.Title.Should().Be("Report");
        document.Info.Author.Should().Be("Ada");
        document.Info.Language.Should().Be("de");
        document.Blocks.Should().ContainSingle().Which.Should().BeOfType<ParagraphBlock>();
    }
}

[Trait("Category", "Unit")]
public sealed class CsvParserTests
{
    [Theory]
    [InlineData("a,b,c\n1,2,3\n", ',')]
    [InlineData("a;b;c\n1;2;3\n", ';')]
    [InlineData("a\tb\n1\t2\n", '\t')]
    [InlineData("a|b\n1|2\n", '|')]
    [InlineData("single\nvalues\n", ',')]
    [InlineData("a,b\n1,2,3\n", ',')]
    public void The_delimiter__is_sniffed_from_the_first_lines(string text, char expected) => CsvParser.Sniff(text, ',').Should().Be(expected);

    [Fact]
    public async Task A_quoted_field__may_span_lines()
    {
        var document = await Fixtures.ParseAsync(new CsvParser(), "id,comment\n1,\"two\nlines\"\n", "csv");

        document.Blocks.OfType<TableBlock>().Single().Cells.Should().Contain(cell => cell.Text == "two\nlines");
    }

    [Theory]
    [InlineData(new[] { "name,age", "Ada,36" }, true)]
    [InlineData(new[] { "1,2", "3,4" }, false)]
    [InlineData(new[] { "name,name", "Ada,36" }, false)]
    [InlineData(new[] { "name,", "Ada,36" }, false)]
    [InlineData(new[] { "a,b", "c,d" }, true)]
    [InlineData(new[] { "a,b", "a,b" }, false)]
    [InlineData(new[] { "a,b" }, false)]
    public void A_header_row__is_detected(string[] lines, bool expected) =>
        CsvParser.HasHeader([.. lines.Select(line => (IReadOnlyList<string>)line.Split(','))]).Should().Be(expected);

    [Fact]
    public async Task Record_mode__maps_columns_to_fields__by_header_or_by_position()
    {
        var named = await Fixtures.ParseAsync(new CsvParser(), "name,age\nAda,36\nGrace\n", "csv", Fixtures.Records);
        var numbered = await Fixtures.ParseAsync(new CsvParser(), "1,2\n3,4\n", "csv", Fixtures.Records);

        named.Blocks.OfType<RecordBlock>().Select(record => record.Fields["age"]).Should().Equal("36", null);
        numbered.Blocks.OfType<RecordBlock>().First().Fields.Should().Equal(new Dictionary<string, string?> { ["column1"] = "1", ["column2"] = "2" });
    }

    [Fact]
    public async Task An_empty_file__is_an_empty_document_and_the_plugin_registers_every_parser()
    {
        (await Fixtures.ParseAsync(new CsvParser(), string.Empty, "csv")).Blocks.Should().BeEmpty();
        (await Fixtures.ParseAsync(new XmlParser(), "<root/>", "xml")).Blocks.Should().BeEmpty();
        (await Fixtures.ParseAsync(new JsonParser(), "42", "json")).Blocks.Should().ContainSingle().Which.Should().BeOfType<ParagraphBlock>();
        new ParsingTextPlugin().Manifest.Implements.Should().Equal(Abstractions.Plugins.PortId.DocumentParser);
        new PlainTextParser().CanParse(new SourceFileInfo("big.txt", "txt", TextParserBase.MaximumBytes + 1), new ParserOptions()).Should().BeFalse();
    }
}
