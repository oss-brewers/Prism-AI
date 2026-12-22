using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using CsCheck;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Chunking.Tests;

[Trait("Category", "Unit")]
public sealed class ChunkIdFactoryTests
{
    [Fact]
    public void An_id__is_deterministic__and_changes_with_the_ordinal__the_text_or_the_document()
    {
        var document = DocumentId.New();
        var id = ChunkIdFactory.Create(document, ChunkKind.Text, 3, "text");

        ChunkIdFactory.Create(document, ChunkKind.Text, 3, "text").Should().Be(id).And.HaveLength(26);
        ChunkIdFactory.Create(document, ChunkKind.Text, 4, "text").Should().NotBe(id);
        ChunkIdFactory.Create(document, ChunkKind.Text, 3, "text!").Should().NotBe(id);
        ChunkIdFactory.Create(DocumentId.New(), ChunkKind.Text, 3, "text").Should().NotBe(id);
        ChunkIdFactory.Create(document, ChunkKind.Table, 3, "text").Should().NotBe(id);
    }
}

[Trait("Category", "Unit")]
public sealed class TokenChunkerProperties
{
    private const long Iterations = 1_000;

    private static readonly Gen<(int Size, int Overlap, int[] Pieces)> _assembly =
        Gen.Select(Gen.Int[64, 200], Gen.Int[0, 50], Gen.Int[1, 150].Array[0, 40]);

    private static readonly Gen<string[]> _paragraphs =
        Gen.Select(Gen.Int[1, 120], Gen.Int[0, 3], (words, sentences) => (words, sentences))
            .Select(shape => string.Join(' ', Enumerable.Range(0, shape.words).Select(word => word % 7 == 0 && shape.sentences > 0 ? string.Create(CultureInfo.InvariantCulture, $"w{word}!") : string.Create(CultureInfo.InvariantCulture, $"w{word}"))))
            .Array[1, 12];

    [Fact]
    public void The_own_pieces_of_the_chunks__in_order__are_the_pieces()
    {
        _assembly.Sample(input =>
        {
            var (segments, pieces) = Samples.Pieces(input.Pieces);
            var chunks = new ChunkAssembler(Samples.Settings(input.Size, input.Overlap), Samples.Words).Assemble(segments, pieces);

            chunks.SelectMany(chunk => chunk.OwnPieces).Should().Equal(pieces);
        }, iter: Iterations);
    }

    [Fact]
    public void Every_chunk__keeps_to_the_target__or_is_a_single_piece()
    {
        _assembly.Sample(input =>
        {
            var (segments, pieces) = Samples.Pieces(input.Pieces);
            var chunks = new ChunkAssembler(Samples.Settings(input.Size, input.Overlap), Samples.Words).Assemble(segments, pieces);

            chunks.Should().OnlyContain(chunk => chunk.Pieces.Sum(piece => piece.Tokens) <= input.Size || chunk.Pieces.Count == 1);
            chunks.Should().OnlyContain(chunk => chunk.Pieces.Take(chunk.Overlap).Sum(piece => piece.Tokens) <= Math.Max(input.Size * input.Overlap / 100, input.Size / 2));
        }, iter: Iterations);
    }

    [Fact]
    public async Task Ordinals_are_consecutive__and_the_same_input_gives_the_same_ids()
    {
        var document = DocumentId.New();
        await _paragraphs.SampleAsync(async paragraphs =>
        {
            var parsed = Samples.Document([.. paragraphs.Select((text, order) => Samples.Paragraph(order, text))]);
            var options = Samples.Options("""{"chunkSize":64,"overlapPercent":20}""", document: document);

            var first = await Samples.ChunkAsync(new TokenChunker(), parsed, options);
            var second = await Samples.ChunkAsync(new TokenChunker(), parsed, options);

            first.Select(chunk => chunk.Ordinal).Should().Equal(Enumerable.Range(0, first.Count));
            second.Select(chunk => chunk.Id).Should().Equal(first.Select(chunk => chunk.Id));
            first.Should().OnlyContain(chunk => chunk.TokenCount == Samples.Words(chunk.Text));
        }, iter: Iterations);
    }
}

[Trait("Category", "Unit")]
public sealed class TokenChunkerTests
{
    [Fact]
    public async Task A_chunk__carries_its_positions__pages__heading_path_and_block_types()
    {
        var first = new Position(0, new BoundingBox(10, 10, 100, 20));
        var second = new Position(2, new BoundingBox(10, 30, 100, 40));
        var document = Samples.Document(
            new HeadingBlock(1, "Energy") { Order = 0 },
            new HeadingBlock(2, "Solar") { Order = 1 },
            Samples.Paragraph(2, "Panels on roofs.", first),
            new ListItemBlock(0, false, "Cheap") { Order = 3, Position = second },
            new HeadingBlock(2, "Wind") { Order = 4 },
            Samples.Paragraph(5, string.Join(' ', Enumerable.Repeat("turbine", 70))));

        var chunks = await Samples.ChunkAsync(new TokenChunker(), document, Samples.Options("""{"chunkSize":64}"""));

        chunks.Should().HaveCount(2);
        chunks[0].Text.Should().Be("Energy\nSolar\nPanels on roofs.\nCheap\nWind");
        chunks[0].HeadingPath.Should().Equal("Energy");
        chunks[0].Positions.Should().Equal(first, second);
        chunks[0].Pages.Should().Equal(1, 3);
        chunks[0].Fields["blockTypes"].Should().BeEquivalentTo(new[] { "heading", "paragraph", "listItem" });
        chunks[1].HeadingPath.Should().Equal("Energy", "Wind");
        chunks[1].Pages.Should().BeEmpty();
        chunks.Should().OnlyContain(chunk => chunk.Kind == ChunkKind.Text && chunk.IndexText == null);
    }

    [Fact]
    public async Task Tables_and_figures__are_chunks_of_their_own_with_their_html_and_image()
    {
        var table = new TableBlock("<table><tr><td>A</td><td>B</td></tr></table>", [new TableCell(0, 0, "A"), new TableCell(0, 1, "B"), new TableCell(1, 0, "C")], "Prices") { Order = 1 };
        var document = Samples.Document(
            Samples.Paragraph(0, "Before the table."),
            table,
            new FigureBlock("img-1", Caption: "A chart", Description: "Bars rising") { Order = 2 },
            new FigureBlock("img-2") { Order = 3 },
            new CodeBlock("cs", "var x = 1;") { Order = 4 },
            new FormulaBlock("E = mc^2") { Order = 5 });

        var chunks = await Samples.ChunkAsync(new TokenChunker(), document, Samples.Options("""{"chunkSize":64,"tableContextWindow":3}"""));

        chunks.Select(chunk => chunk.Kind).Should().Equal(ChunkKind.Text, ChunkKind.Table, ChunkKind.Figure, ChunkKind.Text);
        chunks[1].Text.Should().Be("Prices\nA\tB\nC");
        chunks[1].Fields["html"].Should().Be(table.Html);
        chunks[1].IndexText.Should().Be("Before the table.\nPrices\nA\tB\nC\nvar x =");
        chunks[2].Text.Should().Be("A chart\nBars rising");
        chunks[2].ImageId.Should().Be("img-1");
        chunks[3].Text.Should().Be("var x = 1;\nE = mc^2");
        chunks.Select(chunk => chunk.Ordinal).Should().Equal(0, 1, 2, 3);
    }

    [Fact]
    public async Task A_table_described_by_the_vision_model__carries_its_description_after_the_caption()
    {
        var table = new TableBlock("<table><tr><td>A</td></tr></table>", [new TableCell(0, 0, "A")], "Prices") { Order = 0, Description = "One price." };

        var chunks = await Samples.ChunkAsync(new TokenChunker(), Samples.Document(table), Samples.Options("""{"chunkSize":64}"""));

        chunks.Single().Text.Should().Be("Prices\nOne price.\nA");
    }

    [Fact]
    public async Task Other_blocks__are_read_as_text__and_an_empty_document_has_no_chunks()
    {
        var document = Samples.Document(
            new HeaderFooterBlock(true, "Header") { Order = 0 },
            new MediaSegmentBlock(TimeSpan.Zero, TimeSpan.FromSeconds(3), "Ada", "Hello") { Order = 1 },
            new MediaSegmentBlock(TimeSpan.Zero, TimeSpan.FromSeconds(3), null, "Again") { Order = 2 },
            new RecordBlock(new Dictionary<string, string?> { ["name"] = "Ada", ["age"] = "36" }, 0) { Order = 3 },
            Samples.Paragraph(4, "   "));

        var chunks = await Samples.ChunkAsync(new TokenChunker(), document, Samples.Options());

        chunks.Single().Text.Should().Be("Header\nAda: Hello\nAgain\nname: Ada; age: 36");
        (await Samples.ChunkAsync(new TokenChunker(), Samples.Document(), Samples.Options())).Should().BeEmpty();
    }

    [Fact]
    public async Task Without_a_counter__tokens_are_estimated_at_one_for_three_characters()
    {
        var options = new ChunkerOptions(DocumentId.New());

        var chunk = (await Samples.ChunkAsync(new TokenChunker(), Samples.Document(Samples.Paragraph(0, "abcdefg")), options)).Single();

        chunk.TokenCount.Should().Be(3);
        ChunkText.Estimate(string.Empty).Should().Be(0);
        new TokenChunker().Descriptor.Id.Should().Be("token");
        new ChunkingPlugin().Manifest.Id.Should().Be(ChunkingPlugin.PluginId);
    }

    [Fact]
    public async Task A_custom_delimiter__splits_at_every_occurrence()
    {
        var text = string.Join("##", Enumerable.Range(0, 6).Select(part => string.Join(' ', Enumerable.Repeat(string.Create(CultureInfo.InvariantCulture, $"p{part}"), 30))));

        var chunks = await Samples.ChunkAsync(new TokenChunker(), Samples.Document(Samples.Paragraph(0, text)), Samples.Options("""{"chunkSize":64,"delimiters":"`##`"}"""));

        chunks.Select(chunk => chunk.Text[..2]).Should().Equal("p0", "p2", "p4");
        chunks.Should().OnlyContain(chunk => chunk.TokenCount <= 64);
    }
}

[Trait("Category", "Unit")]
public sealed class TokenChunkerOptionsTests
{
    [Fact]
    public void No_settings__give_the_defaults()
    {
        TokenChunkerOptions.From(null).Should().Be(TokenChunkerOptions.Default);
        TokenChunkerOptions.From(JsonDocument.Parse("[]").RootElement).Should().Be(TokenChunkerOptions.Default);
        TokenChunkerOptions.Default.Should().Be(new TokenChunkerOptions(512, 0, "\n!?;。！？；", 0, 0));
        TokenChunkerOptions.Default.Validate().Should().BeEmpty();
    }

    [Fact]
    public void Settings__are_read()
    {
        var options = TokenChunkerOptions.From(JsonDocument.Parse("""{"chunkSize":128,"overlapPercent":25,"delimiters":"`##`","tableContextWindow":64,"imageContextWindow":32}""").RootElement);

        options.Should().Be(new TokenChunkerOptions(128, 25, "`##`", 64, 32));
        options.OverlapTokens.Should().Be(32);
    }

    [Theory]
    [InlineData("""{"chunkSize":63}""", "*chunk size is 63*")]
    [InlineData("""{"chunkSize":8193}""", "*chunk size*")]
    [InlineData("""{"overlapPercent":51}""", "*overlap is 51*")]
    [InlineData("""{"overlapPercent":-1}""", "*overlap*")]
    [InlineData("""{"tableContextWindow":2049}""", "*table context window*")]
    [InlineData("""{"imageContextWindow":-1}""", "*image context window*")]
    [InlineData("""{"delimiters":"`x"}""", "*back-quote*")]
    [InlineData("""{"delimiters":5}""", "*'delimiters' must be a string*")]
    [InlineData("""{"chunkSize":"big"}""", "*'chunkSize' must be a whole number*")]
    [InlineData("""{"chunkSize":1.5}""", "*whole number*")]
    public void Settings_out_of_range_or_of_the_wrong_type__are_rejected(string settings, string message)
    {
        var act = () => TokenChunkerOptions.From(JsonDocument.Parse(settings).RootElement);

        act.Should().Throw<PermanentPortException>().WithMessage(message);
    }
}

[Trait("Category", "Unit")]
public sealed class OneChunkerTests
{
    [Fact]
    public async Task The_single_chunk__holds_all_the_text()
    {
        var document = Samples.Document(new HeadingBlock(1, "Title") { Order = 0 }, Samples.Paragraph(1, " Body text. ", new Position(1, new BoundingBox(0, 0, 10, 10))), new TableBlock("<table/>", [new TableCell(0, 0, "cell")]) { Order = 2 });

        var chunk = (await Samples.ChunkAsync(new OneChunker(), document, Samples.Options())).Single();

        chunk.Should().BeEquivalentTo(new { Kind = ChunkKind.Whole, Ordinal = 0, Text = "Title\nBody text.\ncell", TokenCount = 4, Pages = new[] { 2 }, IndexText = (string?)null });
        chunk.Fields.Should().NotContainKey("warnings");
        (await Samples.ChunkAsync(new OneChunker(), Samples.Document(), Samples.Options())).Should().BeEmpty();
        new OneChunker().Descriptor.Id.Should().Be("one");
    }

    [Fact]
    public async Task A_document_over_the_limit__is_searched_by_its_start_and_warned_about()
    {
        var document = Samples.Document(Samples.Paragraph(0, string.Join(' ', Enumerable.Range(0, 50).Select(number => string.Create(CultureInfo.InvariantCulture, $"w{number}")))));

        var chunk = (await Samples.ChunkAsync(new OneChunker(), document, Samples.Options(limit: 10))).Single();

        chunk.TokenCount.Should().Be(50);
        Samples.Words(chunk.IndexText!).Should().Be(10);
        chunk.IndexText.Should().StartWith("w0 w1").And.Contain("w9").And.NotContain("w10");
        chunk.Fields["warnings"].Should().BeEquivalentTo(new[] { OneChunker.Truncated });
        ChunkText.Prefix("ab😀", 3, text => text.Length).Should().Be("ab");
    }
}

/// <summary>Three parsed documents chunked with the default options, compared with their golden chunk files.</summary>
[Trait("Category", "Unit")]
public sealed class TokenChunkerGoldenTests
{
    private const string Root = "tests/PrismRag.Plugins.Chunking.Tests/Fixtures";
    private static readonly DocumentId _document = DocumentId.Parse("doc_0000000000000000000000000000c0de");
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter() } };

    public static TheoryData<string> Fixtures => [.. Directory.GetFiles(SolutionRoot.Combine(Root), "*.parsed.json").Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task A_document_with_the_default_options__gives_its_golden_chunks(string fixture)
    {
        var path = SolutionRoot.Combine($"{Root}/{fixture}");
        var document = ParsedDocumentSerializer.Deserialize(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));

        var chunks = await Samples.ChunkAsync(new TokenChunker(), document, new ChunkerOptions(_document));
        var actual = JsonSerializer.Serialize(chunks, _json).ReplaceLineEndings("\n") + "\n";

        var golden = path.Replace(".parsed.json", ".chunks.json", StringComparison.Ordinal);
        if (Environment.GetEnvironmentVariable("PRISMRAG_UPDATE_GOLDEN") == "1")
        {
            await File.WriteAllTextAsync(golden, actual, TestContext.Current.CancellationToken);
        }

        File.Exists(golden).Should().BeTrue($"{fixture} has a golden chunk file; write it with PRISMRAG_UPDATE_GOLDEN=1 and review it");

        // The formatter may lay the file out its own way; what counts is the JSON, read and written again alike.
        Canonical(actual).Should().Be(Canonical(await File.ReadAllTextAsync(golden, TestContext.Current.CancellationToken)), $"{fixture} chunks to its golden chunks");
    }

    private static string Canonical(string json) => System.Text.Json.Nodes.JsonNode.Parse(json)!.ToJsonString(_json);

    [Fact]
    public void The_canonical_form__ignores_layout_only()
    {
        Canonical("[ 1,\n 2 ]").Should().Be(Canonical("[1, 2]")).And.NotBe(Canonical("[2, 1]"));
    }
}
