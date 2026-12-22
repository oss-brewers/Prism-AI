using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Storage;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Tests.Documents;

public sealed class ParsedDocumentSerializationTests
{
    private static readonly WorkspaceId _workspace = WorkspaceId.New();
    private static readonly DocumentId _document = DocumentId.New();

    private static readonly string[] _discriminators =
        ["heading", "paragraph", "listItem", "table", "figure", "formula", "code", "headerFooter", "mediaSegment", "record"];

    [Fact]
    public void Json__every_block_type__round_trips_with_its_discriminator()
    {
        var document = Sample();

        var json = ParsedDocumentSerializer.Serialize(document);
        var back = ParsedDocumentSerializer.Deserialize(json);

        foreach (var discriminator in _discriminators)
        {
            json.Should().Contain($"\"type\":\"{discriminator}\"");
        }

        back.Blocks.Select(block => block.GetType()).Should().Equal(document.Blocks.Select(block => block.GetType()));
        back.Should().BeEquivalentTo(document, options => options.PreferringRuntimeMemberTypes());
    }

    [Fact]
    public void Block__every_derived_type_has_a_discriminator()
    {
        var derived = typeof(Block).Assembly.GetTypes().Where(type => type.IsSubclassOf(typeof(Block))).ToArray();

        derived.Should().HaveCount(_discriminators.Length);
        Sample().Blocks.Select(block => block.GetType()).Should().BeEquivalentTo(derived);
    }

    [Fact]
    public void Json__utf8_bytes__round_trip()
    {
        var document = Sample();

        var back = ParsedDocumentSerializer.Deserialize(ParsedDocumentSerializer.SerializeToUtf8Bytes(document));

        back.Should().BeEquivalentTo(document, options => options.PreferringRuntimeMemberTypes());
    }

    [Fact]
    public void Json__the_schema_version_is_written_first()
    {
        var json = ParsedDocumentSerializer.Serialize(Sample());

        json.Should().StartWith("{\"schemaVersion\":1,");
        ParsedDocumentSerializer.Deserialize(json).SchemaVersion.Should().Be(ParsedDocument.CurrentSchemaVersion);
    }

    [Fact]
    public void Json__positions_are_preserved()
    {
        var back = ParsedDocumentSerializer.Deserialize(ParsedDocumentSerializer.Serialize(Sample()));

        var heading = back.Blocks[0];
        heading.Position.Should().Be(new Position(0, new BoundingBox(72, 80.5, 523.25, 104)));
        heading.Position!.Box.Width.Should().Be(451.25);
        heading.Position.Box.Height.Should().Be(23.5);
        back.Blocks[1].Position.Should().BeNull("a block without a position stays without one");
        back.Blocks[1].Order.Should().Be(1);
    }

    [Fact]
    public void Deserialize__an_unknown_block_type__fails_and_names_it()
    {
        var json = ParsedDocumentSerializer.Serialize(Sample()).Replace("\"type\":\"formula\"", "\"type\":\"hologram\"", StringComparison.Ordinal);

        var act = () => ParsedDocumentSerializer.Deserialize(json);

        act.Should().Throw<JsonException>().WithMessage("*hologram*");
    }

    [Fact]
    public void Deserialize__a_block_without_a_type__fails_clearly()
    {
        const string Json = """{"schemaVersion":1,"info":{"sourceFormat":"txt","parserId":"text"},"blocks":[{"text":"x","order":0}]}""";

        var act = () => ParsedDocumentSerializer.Deserialize(Json);

        act.Should().Throw<JsonException>().WithMessage("*type*");
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public void Deserialize__a_schema_version_this_host_does_not_read__fails_and_names_it(int version)
    {
        var json = ParsedDocumentSerializer.Serialize(Sample() with { SchemaVersion = version });

        var act = () => ParsedDocumentSerializer.Deserialize(json);

        act.Should().Throw<JsonException>().WithMessage($"*schema version {version}*");
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{")]
    [InlineData("""{"schemaVersion":1,"blocks":[]}""")]
    public void Deserialize__text_that_is_not_a_parsed_document__fails_with_a_json_error(string json)
    {
        var act = () => ParsedDocumentSerializer.Deserialize(json);

        act.Should().Throw<JsonException>();
    }

    private static ParsedDocument Sample() => new()
    {
        Info = new DocumentInfo
        {
            SourceFormat = "pdf",
            ParserId = "pdf.layout",
            ParserVersion = "1.2.0",
            Title = "Annual report",
            Author = "Finance",
            Language = "en",
            PageCount = 12,
        },
        Blocks =
        [
            new HeadingBlock(1, "Annual report") { Order = 0, Position = new Position(0, new BoundingBox(72, 80.5, 523.25, 104)) },
            new ParagraphBlock("Revenue grew.") { Order = 1, Language = "en" },
            new ListItemBlock(0, true, "First point") { Order = 2 },
            new TableBlock("<table><tr><th>Year</th></tr><tr><td>2026</td></tr></table>", [new TableCell(0, 0, "Year", IsHeader: true), new TableCell(1, 0, "2026")], "Table 1")
            {
                Order = 3,
                Position = new Position(1, new BoundingBox(72, 200, 400, 260)),
            },
            new FigureBlock("img1", "Figure 1", "A bar chart of revenue.", "Revenue 2026") { Order = 4 },
            new FormulaBlock("E = mc^2", "E equals m c squared") { Order = 5 },
            new CodeBlock("csharp", "var x = 1;") { Order = 6 },
            new HeaderFooterBlock(true, "Confidential") { Order = 7 },
            new MediaSegmentBlock(TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(4), "Speaker 1", "Welcome.") { Order = 8 },
            new RecordBlock(new Dictionary<string, string?> { ["name"] = "Ada", ["team"] = null }, 0) { Order = 9 },
        ],
        Outline = [new OutlineEntry(1, "Annual report", 0, 0)],
        Images = [new ImageAsset("img1", BlobKey.DocumentImage(_workspace, _document, "abc", "png"), "image/png", 640, 480)],
        Warnings = [new StageWarning("parse.page-skipped", "Page 7 could not be read.", 6)],
    };
}

public sealed class ChunkTests
{
    private static readonly DocumentId _document = DocumentId.New();

    [Fact]
    public void ComputeId__the_same_input__gives_the_same_id()
    {
        var first = Chunk.ComputeId(_document, ChunkKind.Text, 4, "Revenue grew.");
        var second = Chunk.ComputeId(_document, ChunkKind.Text, 4, "Revenue grew.");

        first.Should().Be(second);
        first.Should().HaveLength(26);
        first.Should().MatchRegex("^[a-z0-9]{26}$");
    }

    [Fact]
    public void ComputeId__a_change_to_any_input__gives_another_id()
    {
        var id = Chunk.ComputeId(_document, ChunkKind.Text, 4, "Revenue grew.");

        string[] others =
        [
            Chunk.ComputeId(DocumentId.New(), ChunkKind.Text, 4, "Revenue grew."),
            Chunk.ComputeId(_document, ChunkKind.Table, 4, "Revenue grew."),
            Chunk.ComputeId(_document, ChunkKind.Text, 5, "Revenue grew."),
            Chunk.ComputeId(_document, ChunkKind.Text, 4, "Revenue grew!"),
        ];

        others.Should().NotContain(id);
        others.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void ComputeId__every_kind__has_an_id_of_its_own()
    {
        var ids = Enum.GetValues<ChunkKind>().Select(kind => Chunk.ComputeId(_document, kind, 0, "text")).ToArray();

        ids.Should().HaveCount(11);
        ids.Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void ComputeId__an_empty_document_or_a_kind_that_does_not_exist__is_refused()
    {
        var noDocument = () => Chunk.ComputeId(default, ChunkKind.Text, 0, "text");
        var noKind = () => Chunk.ComputeId(_document, (ChunkKind)99, 0, "text");

        noDocument.Should().Throw<ArgumentException>();
        noKind.Should().Throw<ArgumentOutOfRangeException>();
    }

    [Fact]
    public void Chunk__starts_without_enrichment_and_takes_fields()
    {
        var chunk = new Chunk { Id = Chunk.ComputeId(_document, ChunkKind.Text, 0, "text"), Kind = ChunkKind.Text, Ordinal = 0, Text = "text" };

        chunk.Fields.Should().BeEmpty();
        chunk.Fields["keywords"] = new[] { "a", "b" };
        chunk.Fields.Should().ContainKey("keywords");
        chunk.HeadingPath.Should().BeEmpty();
    }
}
