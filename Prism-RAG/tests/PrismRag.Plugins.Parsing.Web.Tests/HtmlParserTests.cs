using System.Text;
using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Parsing.Web.Tests;

public sealed class HtmlFixture : DocumentParserFixture
{
    public override IDocumentParser Parser { get; } = new HtmlParser();

    public override IReadOnlyList<ParserFixtureFile> Files { get; } =
    [
        .. ParserFixtureFile.In("tests/PrismRag.Plugins.Parsing.Web.Tests/Fixtures", "*.html"),
        .. ParserFixtureFile.In("tests/PrismRag.Plugins.Parsing.Web.Tests/Fixtures", "*.htm"),
        .. ParserFixtureFile.In("tests/PrismRag.Plugins.Parsing.Web.Tests/Fixtures", "*.xhtml"),
    ];
}

[Trait("Category", "Conformance")]
public sealed class HtmlParserConformance(HtmlFixture fixture) : DocumentParserConformanceTests<HtmlFixture>(fixture), IClassFixture<HtmlFixture>;

[Trait("Category", "Unit")]
public sealed class HtmlParserTests
{
    private const string Page = """
        <html><head><title>T</title><script>var secret = 'never';</script></head><body>
        <nav><a href="/menu">Menu</a></nav>
        <main><h1>Title</h1><p>Body text with <a href="/docs/a">a link</a>.</p></main>
        <footer>Footer text</footer>
        <script>document.write('injected');</script>
        </body></html>
        """;

    private static async Task<ParsedDocument> ParseAsync(string html, string? settings = null)
    {
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(html));
        var request = new ParseRequest
        {
            Workspace = WorkspaceId.New(),
            Document = DocumentId.New(),
            File = new SourceFileInfo("page.html", "html", content.Length),
            Content = content,
            Options = new ParserOptions { Settings = settings is null ? null : JsonDocument.Parse(settings).RootElement },
        };
        return await new HtmlParser().ParseAsync(request, new Progress<StageProgress>(), TestContext.Current.CancellationToken);
    }

    private static string AllText(ParsedDocument document) => string.Join("\n", document.Blocks.Select(block => block switch
    {
        HeadingBlock heading => heading.Text,
        ParagraphBlock paragraph => paragraph.Text,
        ListItemBlock item => item.Text,
        CodeBlock code => code.Text,
        TableBlock table => table.Html,
        _ => string.Empty,
    }));

    [Fact]
    public async Task Navigation_and_footer__are_removed_when_the_option_is_on__and_kept_when_off()
    {
        var removed = AllText(await ParseAsync(Page));
        var kept = AllText(await ParseAsync(Page, """{"removeBoilerplate":false}"""));

        removed.Should().Contain("Body text").And.NotContain("Menu").And.NotContain("Footer text");
        kept.Should().Contain("Menu").And.Contain("Footer text").And.Contain("Body text");
    }

    [Fact]
    public async Task Script_content__is_never_emitted()
    {
        foreach (var settings in new[] { null, """{"removeBoilerplate":false}""" })
        {
            AllText(await ParseAsync(Page, settings)).Should().NotContain("never").And.NotContain("injected");
        }
    }

    [Fact]
    public async Task Relative_links__are_resolved_against_the_base_url()
    {
        var configured = AllText(await ParseAsync(Page, """{"baseUrl":"https://example.org/site/"}"""));
        var declared = AllText(await ParseAsync("<html><head><base href=\"https://docs.example.org/\"></head><body><p><a href=\"x/y\">here</a> and <a href=\"#top\">top</a> and <a href=\"https://other.example/\">https://other.example/</a></p></body></html>"));
        var unresolved = AllText(await ParseAsync("<p><a href=\"rel\">text</a><a href=\"https://a.example/\"></a></p>"));

        configured.Should().Contain("a link (https://example.org/docs/a)");
        declared.Should().Contain("here (https://docs.example.org/x/y)").And.Contain(" and top and https://other.example/");
        unresolved.Should().Contain("text (rel)").And.Contain("https://a.example/");
    }

    [Fact]
    public async Task A_rooted_path__stays_relative_on_every_platform__and_a_file_address_stays_absolute()
    {
        // On Unix a rooted path also reads as an absolute file URI; a web page never means one.
        var text = AllText(await ParseAsync("<html><head><base href=\"/root/\"></head><body><p><a href=\"/guide\">guide</a> <a href=\"file:///share/a.txt\">file</a></p></body></html>"));

        text.Should().Contain("guide (/guide)").And.Contain("file (file:///share/a.txt)");
    }

    [Fact]
    public async Task A_table_with_colspan_and_rowspan__keeps_its_merged_cells()
    {
        var document = await ParseAsync("<table><tr><th colspan=\"2\">A</th></tr><tr><td rowspan=\"2\">B</td><td>C</td></tr><tr><td>D</td></tr></table>");

        var table = document.Blocks.OfType<TableBlock>().Single();
        table.Cells.Should().Equal(
            new TableCell(0, 0, "A", 1, 2, true),
            new TableCell(1, 0, "B", 2, 1),
            new TableCell(1, 1, "C"),
            new TableCell(2, 1, "D"));
        table.Html.Should().Be("<table><tr><th colspan=\"2\">A</th></tr><tr><td rowspan=\"2\">B</td><td>C</td></tr><tr><td>D</td></tr></table>");
    }

    [Fact]
    public async Task Malformed_html__is_tolerated()
    {
        var document = await ParseAsync("<h2>Open<p>text <b>bold<div>more</p></td><li>item");

        AllText(document).Should().Contain("Open").And.Contain("text bold").And.Contain("item");
        (await ParseAsync(string.Empty)).Blocks.Should().BeEmpty();
    }

    [Fact]
    public async Task Roles__preformatted_text__images__and_odd_lists__are_read_as_their_kind()
    {
        var document = await ParseAsync("""
            <div role="navigation">Skip me</div><div role="main">
            <pre>plain   preformatted</pre>
            <p><img src="a.png"><img src="b.png" alt="A chart"> after</p>
            <ul><p>loose</p><li>An <a href="/x">item link</a><ul><li>nested</li></ul></li><li></li></ul>
            <p>cell <span>inline <em>deep</em></span><br>next</p>
            <table><tr><td>first<br>second <b>bold</b></td></tr></table>
            </div>
            """, """{"baseUrl":"https://example.org/"}""");

        var text = AllText(document);
        text.Should().NotContain("Skip me");
        document.Blocks.OfType<CodeBlock>().Single().Should().Be(new CodeBlock(string.Empty, "plain   preformatted") { Order = 0 });
        text.Should().Contain("A chart after").And.Contain("loose").And.Contain("cell inline deep\nnext");
        document.Blocks.OfType<TableBlock>().Single().Cells.Single().Text.Should().Be("first second bold");
        document.Blocks.OfType<ListItemBlock>().Select(item => (item.Depth, item.Text)).Should().Equal((0, "An item link (https://example.org/x)"), (1, "nested"));
        new HtmlParser().Descriptor.Formats.Should().Contain("xhtml");
    }

    [Fact]
    public async Task The_title_and_language__come_from_the_page()
    {
        var document = await ParseAsync("<html lang=\"fr\"><head><title> Bonjour </title></head><body><p>x</p></body></html>");

        document.Info.Title.Should().Be("Bonjour");
        document.Info.Language.Should().Be("fr");
        new ParsingWebPlugin().Manifest.Id.Should().Be(ParsingWebPlugin.PluginId);
    }
}
