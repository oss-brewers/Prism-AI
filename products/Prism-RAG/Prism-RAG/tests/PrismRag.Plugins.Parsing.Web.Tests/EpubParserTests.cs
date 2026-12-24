using PrismRag.Abstractions.Documents;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Parsing.Web.Tests;

public sealed class EpubFixture : DocumentParserFixture
{
    public const string Root = "tests/PrismRag.Plugins.Parsing.Web.Tests/Fixtures/epub";

    public override IDocumentParser Parser { get; } = new EpubParser();

    public override IReadOnlyList<ParserFixtureFile> Files { get; } = ParserFixtureFile.In(Root, "*.epub");

    public override IReadOnlyList<(string Extension, byte[] Content)> MalformedInputs { get; } = [("epub", "not a zip archive"u8.ToArray()), ("epub", [0x50, 0x4B, 0x05, 0x06, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0])];
}

[Trait("Category", "Conformance")]
public sealed class EpubParserConformance(EpubFixture fixture) : DocumentParserConformanceTests<EpubFixture>(fixture), IClassFixture<EpubFixture>
{
    [Fact]
    public async Task Chapters__come_in_spine_order_with_the_contents_as_outline()
    {
        var document = await ParseAsync("spine-order.epub");

        document.Blocks.OfType<HeadingBlock>().Select(heading => heading.Text).Should().Equal("First letter", "Second letter", "Third letter");
        document.Outline.Select(entry => (entry.Level, entry.Title)).Should().Equal((1, "First letter"), (1, "Second letter"), (1, "Third letter"));
        document.Outline.Select(entry => entry.BlockOrder).Should().Equal(document.Blocks.OfType<HeadingBlock>().Select(heading => (int?)heading.Order));
    }

    [Fact]
    public async Task A_nested_contents__gives_nested_outline_entries_and_the_metadata()
    {
        var document = await ParseAsync("nested-contents.epub");

        document.Outline.Select(entry => (entry.Level, entry.Title)).Should().Equal((1, "Sources"), (1, "Courses"), (2, "Meanders"), (1, "Mouths"));
        (document.Info.Title, document.Info.Author).Should().Be(("A Field Guide to Rivers", "Rowan Ashby"));
    }

    [Fact]
    public async Task An_epub_2_contents__is_read_from_its_ncx()
    {
        var document = await ParseAsync("ncx-contents.epub");

        document.Outline.Select(entry => entry.Title).Should().Equal("Making the dough", "Baking");
        document.Blocks.OfType<TableBlock>().Should().ContainSingle();
        document.Blocks.OfType<ListItemBlock>().Select(item => item.Ordered).Should().Equal(true, true);
    }

    private async Task<ParsedDocument> ParseAsync(string name)
    {
        await using var content = File.OpenRead(SolutionRoot.Combine($"{EpubFixture.Root}/{name}"));
        return await Fixture.Parser.ParseAsync(
            new ParseRequest { Workspace = WorkspaceId.New(), Document = DocumentId.New(), File = new SourceFileInfo(name, "epub", content.Length), Content = content },
            new Progress<StageProgress>(),
            TestContext.Current.CancellationToken);
    }
}
