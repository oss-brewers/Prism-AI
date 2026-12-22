using System.Text.Json;

namespace PrismRag.Plugins.Connectors.Productivity.Tests;

/// <summary>Notion's blocks as Markdown, its rich text, and its page properties as text (WP-8.4).</summary>
[Trait("Category", "Unit")]
public sealed class NotionRenderingTests
{
    private static JsonElement Json(string json) => JsonDocument.Parse(json).RootElement.Clone();

    private static string Rich(string text) => $$"""{"rich_text":[{"plain_text":"{{text}}"}]}""";

    [Theory]
    [InlineData("heading_1", 0, "# T\n\n")]
    [InlineData("heading_2", 0, "## T\n\n")]
    [InlineData("heading_3", 0, "### T\n\n")]
    [InlineData("paragraph", 1, "  T\n\n")]
    [InlineData("bulleted_list_item", 1, "  - T\n")]
    [InlineData("toggle", 0, "- T\n")]
    [InlineData("numbered_list_item", 2, "    1. T\n")]
    [InlineData("quote", 0, "> T\n\n")]
    [InlineData("callout", 0, "> T\n\n")]
    [InlineData("synced_block", 0, "T\n\n")]
    public void A_text_block__is_its_markdown(string type, int depth, string expected) =>
        NotionConnector.Block(Json($$"""{"type":"{{type}}","{{type}}":{{Rich("T")}}}"""), depth).Should().Be(expected);

    [Fact]
    public void The_other_blocks__are_their_markdown__and_an_empty_one_is_nothing()
    {
        NotionConnector.Block(Json("""{"type":"to_do","to_do":{"rich_text":[{"plain_text":"Ship"}],"checked":true}}"""), 0).Should().Be("- [x] Ship\n");
        NotionConnector.Block(Json("""{"type":"to_do","to_do":{"rich_text":[{"plain_text":"Ship"}]}}"""), 0).Should().Be("- [ ] Ship\n");
        NotionConnector.Block(Json("""{"type":"code","code":{"rich_text":[{"plain_text":"x = 1"}],"language":"python"}}"""), 0).Should().Be("```python\nx = 1\n```\n\n");
        NotionConnector.Block(Json("""{"type":"code","code":{"rich_text":[{"plain_text":"x"}]}}"""), 0).Should().Be("```\nx\n```\n\n");
        NotionConnector.Block(Json("""{"type":"divider","divider":{}}"""), 0).Should().Be("---\n\n");
        NotionConnector.Block(Json("""{"type":"child_page","child_page":{"title":"Leave"}}"""), 1).Should().Be("  - Leave\n");
        NotionConnector.Block(Json("""{"type":"image","image":{"type":"external","external":{"url":"https://img.example/a.png"},"caption":[{"plain_text":"A chart"}]}}"""), 0).Should().Be("![A chart](https://img.example/a.png)\n\n");
        NotionConnector.Block(Json("""{"type":"image","image":{"type":"file","file":{"url":"https://files.example/b.png"}}}"""), 0).Should().Be("![](https://files.example/b.png)\n\n");
        NotionConnector.Block(Json("""{"type":"bookmark","bookmark":{"url":"https://site.example"}}"""), 0).Should().Be("<https://site.example>\n\n");
        NotionConnector.Block(Json("""{"type":"embed","embed":{}}"""), 0).Should().BeEmpty();
        NotionConnector.Block(Json("""{"type":"link_preview","link_preview":{"url":"https://a.example"}}"""), 0).Should().Be("<https://a.example>\n\n");
        NotionConnector.Block(Json("""{"type":"paragraph","paragraph":{"rich_text":[]}}"""), 0).Should().BeEmpty();
        NotionConnector.Block(Json("""{"type":"table_of_contents"}"""), 0).Should().BeEmpty();
        NotionConnector.Block(Json("""{"type":"unsupported","unsupported":"not an object"}"""), 0).Should().BeEmpty();
    }

    [Fact]
    public void Rich_text__keeps_code__bold__italic_and_links()
    {
        var parts = Json("""
            [
              {"plain_text":"a","annotations":{"code":true,"bold":false,"italic":false}},
              {"plain_text":"b","annotations":{"bold":true,"italic":true}},
              {"plain_text":"c","href":"https://c.example"},
              {"plain_text":"d","href":null,"annotations":{}},
              {"plain_text":"e","href":""},
              {"annotations":{"code":false}}
            ]
            """);

        NotionConnector.RichText(parts).Should().Be("`a`***b***[c](https://c.example)de");
    }

    [Theory]
    [InlineData("""{"type":"title","title":[{"plain_text":"Leave"}]}""", "Leave")]
    [InlineData("""{"type":"rich_text","rich_text":[{"plain_text":"Text"}]}""", "Text")]
    [InlineData("""{"type":"number","number":4.5}""", "4.5")]
    [InlineData("""{"type":"select","select":{"name":"Open"}}""", "Open")]
    [InlineData("""{"type":"status","status":{"name":"Done"}}""", "Done")]
    [InlineData("""{"type":"multi_select","multi_select":[{"name":"a"},{"name":"b"}]}""", "a, b")]
    [InlineData("""{"type":"date","date":{"start":"2026-12-01","end":"2026-12-04"}}""", "2026-12-01 – 2026-12-04")]
    [InlineData("""{"type":"date","date":{"start":"2026-12-01","end":null}}""", "2026-12-01")]
    [InlineData("""{"type":"checkbox","checkbox":true}""", "yes")]
    [InlineData("""{"type":"checkbox","checkbox":false}""", "no")]
    [InlineData("""{"type":"url","url":"https://a.example"}""", "https://a.example")]
    [InlineData("""{"type":"email","email":"dana@example.com"}""", "dana@example.com")]
    [InlineData("""{"type":"phone_number","phone_number":"+1 555"}""", "+1 555")]
    [InlineData("""{"type":"people","people":[{"name":"Dana"},{"id":"u2"}]}""", "Dana")]
    public void A_property__is_its_text(string json, string expected) => NotionConnector.PropertyText(Json(json)).Should().Be(expected);

    [Theory]
    [InlineData("""{"type":"title","title":null}""")]
    [InlineData("""{"type":"number","number":null}""")]
    [InlineData("""{"type":"select","select":null}""")]
    [InlineData("""{"type":"multi_select"}""")]
    [InlineData("""{"type":"date","date":null}""")]
    [InlineData("""{"type":"checkbox","checkbox":null}""")]
    [InlineData("""{"type":"url","url":null}""")]
    [InlineData("""{"type":"people","people":null}""")]
    [InlineData("""{"type":"formula","formula":{"type":"string","string":"x"}}""")]
    public void An_empty_or_unknown_property__has_no_text(string json) => NotionConnector.PropertyText(Json(json)).Should().BeNull();
}
