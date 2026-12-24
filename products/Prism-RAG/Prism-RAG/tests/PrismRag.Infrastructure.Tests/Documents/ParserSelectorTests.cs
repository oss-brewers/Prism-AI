using PrismRag.Abstractions.Documents;
using PrismRag.Infrastructure.Documents;

namespace PrismRag.Infrastructure.Tests.Documents;

[Trait("Category", "Unit")]
public sealed class ParserSelectorTests
{
    private sealed class FakeParser(string id, params string[] formats) : IDocumentParser
    {
        public ParserDescriptor Descriptor { get; } = new() { Id = id, DisplayName = id, Version = "1", Formats = formats };

        public bool CanParse(SourceFileInfo file, ParserOptions options) => file.Length < 1000;

        public Task<ParsedDocument> ParseAsync(ParseRequest request, IProgress<StageProgress> progress, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private static readonly FakeParser _basic = new("pdf.text", "pdf");
    private static readonly FakeParser _layout = new("pdf.layout", "pdf");
    private static readonly FakeParser _vision = new("pdf.vision", "pdf");
    private static readonly FakeParser _markdown = new("text.markdown", "md");

    private static SourceFileInfo Pdf(long length = 10) => new("a.pdf", "pdf", length, "application/pdf");

    private static ParserSelector Selector(Func<string, bool>? isAvailable = null) => new(new ParserRegistry([_basic, _layout, _vision, _markdown], isAvailable));

    [Fact]
    public void An_override__wins()
    {
        Selector().Select(Pdf(), new ParserOptions(), new ParserChoice("pdf.vision", new Dictionary<string, string> { ["pdf"] = "pdf.layout" })).Should().BeSameAs(_vision);
    }

    [Fact]
    public void The_template_preference__comes_next()
    {
        Selector().Select(Pdf(), new ParserOptions(), new ParserChoice(null, new Dictionary<string, string> { ["pdf"] = "pdf.layout" })).Should().BeSameAs(_layout);
        Selector().Select(Pdf(), new ParserOptions(), new ParserChoice("missing", new Dictionary<string, string> { ["pdf"] = "pdf.layout" })).Should().BeSameAs(_layout);
    }

    [Fact]
    public void The_default_for_the_format__comes_last()
    {
        Selector().Select(Pdf(), new ParserOptions()).Should().BeSameAs(_basic);
        Selector().Select(new SourceFileInfo("a.md", "md", 5), new ParserOptions()).Should().BeSameAs(_markdown);
        Selector().Select(new SourceFileInfo("a.xyz", "xyz", 5), new ParserOptions()).Should().BeNull();
    }

    [Fact]
    public void An_unavailable_parser__or_one_that_cannot_read_the_file__is_not_selected()
    {
        var withoutBasic = Selector(id => id != "pdf.text");

        withoutBasic.Select(Pdf(), new ParserOptions(), new ParserChoice("pdf.text")).Should().BeSameAs(_layout);
        Selector().Select(Pdf(length: 5000), new ParserOptions()).Should().BeNull("no parser can read a file that large");
    }

    [Fact]
    public void The_registry__lists_its_catalogue_and_refuses_two_parsers_of_one_id()
    {
        var registry = new ParserRegistry([_basic, _layout], id => id == "pdf.text");
        var act = () => new ParserRegistry([_basic, new FakeParser("pdf.text", "pdf")]);

        registry.Catalog().Select(entry => (entry.Descriptor.Id, entry.IsAvailable)).Should().Equal(("pdf.text", true), ("pdf.layout", false));
        registry.IsAvailable("missing").Should().BeFalse();
        registry.Find("pdf.layout").Should().BeSameAs(_layout);
        act.Should().Throw<ArgumentException>().WithMessage("*pdf.text*");
    }
}
