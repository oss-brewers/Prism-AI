using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using CsCheck;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Chunking.Tests;

internal static class Titles
{
    public static HeadingBlock H(int level, string text) => new(level, text) { Order = 0 };

    public static ParagraphBlock P(string text) => new(text) { Order = 0 };

    public static ParsedDocument Document(params Block[] blocks) => Samples.Document([.. blocks.Select((block, order) => block with { Order = order })]);

    public static ChunkerOptions Options(string json) => Samples.Options(json);

    public static async Task<IReadOnlyList<Chunk>> ChunkAsync(ParsedDocument document, string json) => await Samples.ChunkAsync(new TitleChunker(), document, Options(json));

    // Words, so that sizes are easy to reason about: one token per three characters.
    public static string Words(int count, string word = "word") => string.Join(' ', Enumerable.Repeat(word, count));
}

[Trait("Category", "Unit")]
public sealed class HeadingDetectorTests
{
    private static IReadOnlyList<HeadingRuleSet> All => [.. HeadingRuleSets.BuiltIn.Values];

    [Fact]
    public void The_parsers_headings__are_used_as_they_are()
    {
        var document = Titles.Document(Titles.H(1, "Intro"), Titles.P("# Not a heading here"), Titles.P("1.1 Nor this"), Titles.P("2 Nor this"));

        var (detected, set) = HeadingDetector.Detect(document, All, minimumMatches: 1, forceRules: false);

        detected.Should().BeSameAs(document);
        set.Should().BeNull();
    }

    [Fact]
    public void Markdown_headings__are_found_with_their_levels_and_lose_their_hashes()
    {
        var document = Titles.Document(Titles.P("# Guide"), Titles.P("Text."), Titles.P("## Setup"), Titles.P("Text."), Titles.P("### Install"), Titles.P("Text."));

        var (detected, set) = HeadingDetector.Detect(document, All, minimumMatches: 3, forceRules: false);

        set.Should().Be("markdown");
        detected.Blocks.OfType<HeadingBlock>().Select(heading => (heading.Level, heading.Text)).Should().Equal((1, "Guide"), (2, "Setup"), (3, "Install"));
    }

    [Fact]
    public void Decimal_numbering__gives_the_depth_of_the_number()
    {
        var document = Titles.Document(Titles.P("1 Introduction"), Titles.P("Body."), Titles.P("1.1 Scope"), Titles.P("1.1.1 Limits"), Titles.P("2 Method"), Titles.P("2.3.4.5 Deep"));

        var (detected, set) = HeadingDetector.Detect(document, All, minimumMatches: 3, forceRules: false);

        set.Should().Be("decimal");
        detected.Blocks.OfType<HeadingBlock>().Select(heading => heading.Level).Should().Equal(1, 2, 3, 1, 4);
    }

    [Fact]
    public void The_articles_of_a_legal_text__select_the_structure_set()
    {
        var document = Titles.Document(Titles.P("Chapter 1 General provisions"), Titles.P("Article 1 Subject matter"), Titles.P("This Regulation lays down rules."), Titles.P("Article 2 Scope"), Titles.P("It applies to processing."), Titles.P("Article 3 Definitions"), Titles.P("第二章 总则"));

        var (detected, set) = HeadingDetector.Detect(document, All, minimumMatches: 3, forceRules: false);

        set.Should().Be("structure");
        detected.Blocks.OfType<HeadingBlock>().Select(heading => (heading.Level, heading.Text)).Should().StartWith([(2, "Chapter 1 General provisions"), (4, "Article 1 Subject matter")]);
        detected.Blocks.OfType<HeadingBlock>().Should().HaveCount(5);
    }

    [Fact]
    public void Too_few_matches__find_no_headings()
    {
        var document = Titles.Document(Titles.P("1 Only one numbered line"), Titles.P("Plain text."), Titles.P("More plain text."));

        var (detected, set) = HeadingDetector.Detect(document, All, minimumMatches: 3, forceRules: false);

        detected.Should().BeSameAs(document);
        set.Should().BeNull();
    }

    [Fact]
    public void The_rules_can_be_forced_over_the_parsers_headings_and_a_long_paragraph_is_never_a_heading()
    {
        var document = Titles.Document(Titles.H(1, "Parser heading"), Titles.P("1 Numbered"), Titles.P("2 " + Titles.Words(80)));

        var (detected, _) = HeadingDetector.Detect(document, All, minimumMatches: 1, forceRules: true);

        detected.Blocks.OfType<HeadingBlock>().Select(heading => heading.Text).Should().Equal("Parser heading", "1 Numbered");
    }

    [Fact]
    public void The_settings__name_built_in_sets_and_add_their_own()
    {
        var sets = HeadingDetector.Sets(JsonDocument.Parse("""{"ruleSets":["roman"],"customRuleSets":{"faq":["^Q:\\s"]}}""").RootElement);

        sets.Select(set => set.Name).Should().Equal("roman", "faq");
        sets[1].LevelOf("Q: How?").Should().Be(1);
        HeadingDetector.Sets(null).Should().HaveCount(4);
        FluentActions.Invoking(() => HeadingDetector.Sets(JsonDocument.Parse("""{"ruleSets":["klingon"]}""").RootElement)).Should().Throw<PermanentPortException>();
        FluentActions.Invoking(() => HeadingRuleSets.Custom("bad", ["(unclosed"])).Should().Throw<PermanentPortException>();
        FluentActions.Invoking(() => HeadingRuleSets.Custom("empty", [])).Should().Throw<PermanentPortException>();
    }
}

[Trait("Category", "Unit")]
public sealed class SectionTreeBuilderTests
{
    [Fact]
    public void Sections__nest_by_level_and_the_content_before_the_first_heading_is_the_preface()
    {
        var root = SectionTreeBuilder.Build(Titles.Document(Titles.P("Preface."), Titles.H(1, "A"), Titles.P("Under A."), Titles.H(2, "A.1"), Titles.P("Under A.1."), Titles.H(1, "B")));

        root.Content.Select(segment => segment.Text).Should().Equal("Preface.");
        root.Children.Select(section => section.Path[^1]).Should().Equal("A", "B");
        root.Children[0].Children.Single().Path.Should().Equal("A", "A.1");
        root.Children[0].All.Select(segment => segment.Text).Should().Equal("A", "Under A.", "A.1", "Under A.1.");
    }

    [Fact]
    public void A_skipped_level__nests_under_the_nearest_lower_one()
    {
        var root = SectionTreeBuilder.Build(Titles.Document(Titles.H(1, "Top"), Titles.H(3, "Deep"), Titles.P("Text."), Titles.H(2, "Middle")));

        var top = root.Children.Single();
        top.Children.Select(section => (section.Level, section.Path[^1])).Should().Equal((3, "Deep"), (2, "Middle"));
    }
}

[Trait("Category", "Unit")]
public sealed class TitleChunkerHierarchyTests
{
    private static readonly ParsedDocument _guide = Titles.Document(
        Titles.P("Read this first."),
        Titles.H(1, "Guide"),
        Titles.P("About the guide."),
        Titles.H(2, "Setup"),
        Titles.P("Install the tool."),
        Titles.H(3, "Windows"),
        Titles.P("Run the installer."),
        Titles.H(2, "Use"),
        Titles.P("Start the tool."));

    [Fact]
    public async Task Each_section_at_the_target_level__is_a_chunk_that_starts_with_its_path()
    {
        var chunks = await Titles.ChunkAsync(_guide, """{"level":2}""");

        chunks.Select(chunk => chunk.Text).Should().Equal(
            "Read this first.",
            "Guide > Setup\nAbout the guide.\nInstall the tool.\nWindows\nRun the installer.",
            "Guide > Use\nStart the tool.");
        chunks[1].HeadingPath.Should().Equal("Guide", "Setup");
    }

    [Fact]
    public async Task The_content_above_the_level__is_a_chunk_of_its_own_when_asked()
    {
        var chunks = await Titles.ChunkAsync(_guide, """{"level":2,"separateParentContent":true}""");

        chunks.Select(chunk => chunk.Text).Should().Equal("Read this first.", "Guide\nAbout the guide.", "Guide > Setup\nInstall the tool.\nWindows\nRun the installer.", "Guide > Use\nStart the tool.");
    }

    [Fact]
    public async Task An_oversize_section__is_split_and_every_part_keeps_the_path()
    {
        var document = Titles.Document(Titles.H(1, "Long"), Titles.P(Titles.Words(100, "alpha") + "\n" + Titles.Words(100, "beta") + "\n" + Titles.Words(100, "gamma")));

        var chunks = await Titles.ChunkAsync(document, """{"level":1,"chunkSize":250}""");

        chunks.Should().HaveCountGreaterThan(1).And.OnlyContain(chunk => chunk.Text.StartsWith("Long\n", StringComparison.Ordinal) && chunk.TokenCount <= 260);
    }

    [Fact]
    public async Task The_first_chunk__is_the_global_context_of_what_is_searched_only()
    {
        var chunks = await Titles.ChunkAsync(_guide, """{"level":2,"globalContext":true,"globalContextTokens":16}""");

        chunks[0].IndexText.Should().BeNull();
        chunks.Skip(1).Should().OnlyContain(chunk => chunk.IndexText!.StartsWith("Read this first.", StringComparison.Ordinal) && !chunk.Text.Contains("Read this first.", StringComparison.Ordinal));
    }

    [Fact]
    public async Task A_table__is_a_chunk_of_its_own_with_its_section_path()
    {
        var table = new TableBlock("<table><tr><td>A</td></tr></table>", [new TableCell(0, 0, "A")]) { Order = 0 };
        var chunks = await Titles.ChunkAsync(Titles.Document(Titles.H(1, "Data"), Titles.P("Before."), table, Titles.P("After.")), """{"level":1}""");

        chunks.Select(chunk => chunk.Kind).Should().Equal(ChunkKind.Text, ChunkKind.Table, ChunkKind.Text);
        chunks[1].HeadingPath.Should().Equal("Data");
    }
}

[Trait("Category", "Unit")]
public sealed class TitleChunkerGroupTests
{
    private static ParsedDocument Handbook(int words) => Titles.Document(
        Titles.H(1, "Leave"),
        Titles.H(2, "Annual"), Titles.P(Titles.Words(words, "annual")),
        Titles.H(2, "Sick"), Titles.P(Titles.Words(words, "sick")),
        Titles.H(2, "Parental"), Titles.P(Titles.Words(words, "parent")),
        Titles.H(1, "Pay"),
        Titles.H(2, "Salary"), Titles.P(Titles.Words(words, "salary")));

    [Fact]
    public async Task Adjacent_small_sections__are_merged_within_the_limit_and_the_path_is_not_prefixed()
    {
        // Words count as tokens here: a section of 50 words, two of which fit in 120 and three do not.
        var chunks = await Titles.ChunkAsync(Handbook(49), """{"mode":"group","level":2,"chunkSize":120}""");

        chunks.Select(chunk => string.Join('/', chunk.HeadingPath)).Should().Equal("Leave", "Leave/Annual", "Leave/Parental", "Pay", "Pay/Salary");
        chunks[1].Text.Should().StartWith("Annual\n").And.Contain("Sick\n").And.NotContain(" > ");
    }

    [Fact]
    public async Task A_merge__does_not_cross_parents()
    {
        var chunks = await Titles.ChunkAsync(Handbook(5), """{"mode":"group","level":2,"chunkSize":2000}""");

        chunks.Where(chunk => chunk.Text.Contains("parent", StringComparison.Ordinal)).Should().ContainSingle().Which.Text.Should().NotContain("salary");
    }

    [Fact]
    public async Task The_level__is_chosen_when_none_is_given()
    {
        var small = SectionTreeBuilder.Build(Handbook(10));
        var large = SectionTreeBuilder.Build(Handbook(200));

        AutoLevelSelector.Select(small, 200, ChunkText.Estimate).Should().Be(1);
        AutoLevelSelector.Select(large, 200, ChunkText.Estimate).Should().Be(2);
        AutoLevelSelector.Select(SectionTreeBuilder.Build(Titles.Document(Titles.P("No headings."))), 200, ChunkText.Estimate).Should().Be(1);
        (await Titles.ChunkAsync(Handbook(20), """{"mode":"group","level":"auto","chunkSize":64}""")).Should().HaveCount(2, "level 1 fits, and the two parts do not fit together");
    }

    [Theory]
    [InlineData("""{"mode":"tree"}""")]
    [InlineData("""{"level":9}""")]
    [InlineData("""{"level":"auto"}""")]
    [InlineData("""{"globalContextTokens":1}""")]
    public void Settings_out_of_range__are_refused(string json) =>
        FluentActions.Invoking(() => TitleChunkerOptions.From(JsonDocument.Parse(json).RootElement)).Should().Throw<PermanentPortException>();
}

[Trait("Category", "Unit")]
public sealed class ChildSplitterTests
{
    [Fact]
    public async Task Children__carry_their_parents_id_and_the_parent_is_not_searched()
    {
        var chunks = await Titles.ChunkAsync(Titles.Document(Titles.H(1, "A"), Titles.P("One. Two. Three.")), """{"level":1,"childDelimiters":"`. `"}""");

        var parent = chunks.Single(chunk => chunk.Kind == ChunkKind.Text);
        parent.Fields[ChildSplitter.SearchableField].Should().Be(false);
        var children = chunks.Where(chunk => chunk.Kind == ChunkKind.Child).ToList();
        children.Should().OnlyContain(child => child.ParentId == parent.Id && child.HeadingPath.SequenceEqual(parent.HeadingPath));
        children.Select(child => child.Text).Should().Equal("A\nOne.", "Two.", "Three.");
        chunks.Select(chunk => chunk.Ordinal).Should().BeInAscendingOrder().And.OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task A_chunk_the_delimiters_do_not_split__has_one_child_with_its_text()
    {
        var chunks = await Samples.ChunkAsync(new TokenChunker(), Titles.Document(Titles.P("No delimiter here")), Samples.Options("""{"childDelimiters":"|"}"""));

        var child = chunks.Single(chunk => chunk.Kind == ChunkKind.Child);
        child.Text.Should().Be(chunks.Single(chunk => chunk.Kind == ChunkKind.Text).Text);
    }

    [Fact]
    public void Child_delimiters_that_are_not_valid__are_refused() =>
        FluentActions.Invoking(() => ChildSplitter.From(JsonDocument.Parse("""{"childDelimiters":"`unclosed"}""").RootElement)).Should().Throw<PermanentPortException>();
}

[Trait("Category", "Unit")]
public sealed class TitleChunkerProperties
{
    private static readonly Gen<ParsedDocument> _documents =
        Gen.OneOf(
                Gen.Int[1, 4].Select(level => (Block)new HeadingBlock(level, "Heading " + level) { Order = 0 }),
                Gen.String[Gen.Char['a', 'z'], 1, 400].Select(text => (Block)new ParagraphBlock(text + ".") { Order = 0 }))
            .Array[1, 30]
            .Select(blocks => Titles.Document(blocks));

    [Fact]
    public void No_content_is_lost_in_either_mode() =>
        _documents.Sample(document =>
        {
            foreach (var settings in new[] { """{"level":2,"chunkSize":128}""", """{"mode":"group","level":"auto","chunkSize":128}""" })
            {
                var chunks = Titles.ChunkAsync(document, settings).GetAwaiter().GetResult();
                var text = string.Concat(chunks.Select(chunk => chunk.Text));
                foreach (var paragraph in document.Blocks.OfType<ParagraphBlock>())
                {
                    text.Replace("\n", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal).Should().Contain(paragraph.Text.Replace(" ", string.Empty, StringComparison.Ordinal));
                }
            }
        }, iter: 100);

    [Fact]
    public void The_token_limit__is_kept_but_for_an_indivisible_piece() =>
        _documents.Sample(document =>
        {
            var chunks = Titles.ChunkAsync(document, """{"level":1,"chunkSize":128,"delimiters":"."}""").GetAwaiter().GetResult();
            chunks.Where(chunk => chunk.Kind == ChunkKind.Text).Should().OnlyContain(chunk => chunk.TokenCount <= 128 || chunk.Text.Split('\n').Any(line => ChunkText.Estimate(line) > 64));
        }, iter: 100);
}

public sealed class TitleFixture : PrismRag.Conformance.ChunkerFixture
{
    public override IChunker Chunker { get; } = new TitleChunker();

    public override JsonElement? Settings { get; } = JsonDocument.Parse("""{"chunkSize":128,"level":1}""").RootElement;

    public override int TokenBudget => 128;

    public override bool PrefixesHeadingPath => true;
}

public sealed class GroupedTitleFixture : PrismRag.Conformance.ChunkerFixture
{
    public override IChunker Chunker { get; } = new TitleChunker();

    public override JsonElement? Settings { get; } = JsonDocument.Parse("""{"chunkSize":128,"mode":"group","level":"auto","childDelimiters":"\n"}""").RootElement;

    public override int TokenBudget => 128;
}

[Trait("Category", "Conformance")]
public sealed class TitleChunkerConformance(TitleFixture fixture) : PrismRag.Conformance.ChunkerConformanceTests<TitleFixture>(fixture), IClassFixture<TitleFixture>;

[Trait("Category", "Conformance")]
public sealed class GroupedTitleChunkerConformance(GroupedTitleFixture fixture) : PrismRag.Conformance.ChunkerConformanceTests<GroupedTitleFixture>(fixture), IClassFixture<GroupedTitleFixture>;

/// <summary>
/// The three parsed documents of the token chunker's golden tests, chunked by the title chunker in each mode and compared
/// with their golden chunk files: hierarchy at level 2 with the global context, and group at the automatic level with
/// child chunks split at line ends.
/// </summary>
[Trait("Category", "Unit")]
public sealed class TitleChunkerGoldenTests
{
    private const string Root = "tests/PrismRag.Plugins.Chunking.Tests/Fixtures";
    private static readonly DocumentId _document = DocumentId.Parse("doc_0000000000000000000000000000c0de");
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, Converters = { new JsonStringEnumConverter() } };

    private static readonly Dictionary<string, string> _modes = new(StringComparer.Ordinal)
    {
        ["hierarchy"] = """{"mode":"hierarchy","level":2,"globalContext":true,"globalContextTokens":32,"chunkSize":128}""",
        ["group"] = """{"mode":"group","level":"auto","chunkSize":128,"childDelimiters":"\n"}""",
    };

    public static TheoryData<string, string> Fixtures
    {
        get
        {
            var data = new TheoryData<string, string>();
            foreach (var fixture in Directory.GetFiles(SolutionRoot.Combine(Root), "*.parsed.json").Select(path => Path.GetFileName(path)).Order(StringComparer.Ordinal))
            {
                foreach (var mode in _modes.Keys.Order(StringComparer.Ordinal))
                {
                    data.Add(fixture, mode);
                }
            }

            return data;
        }
    }

    [Theory]
    [MemberData(nameof(Fixtures))]
    public async Task A_document_in_each_mode__gives_its_golden_chunks(string fixture, string mode)
    {
        var path = SolutionRoot.Combine($"{Root}/{fixture}");
        var document = ParsedDocumentSerializer.Deserialize(await File.ReadAllTextAsync(path, TestContext.Current.CancellationToken));
        var options = new ChunkerOptions(_document) { Settings = JsonDocument.Parse(_modes[mode]).RootElement };

        var chunks = await Samples.ChunkAsync(new TitleChunker(), document, options);
        var actual = JsonSerializer.Serialize(chunks, _json).ReplaceLineEndings("\n") + "\n";

        var golden = path.Replace(".parsed.json", $".title-{mode}.chunks.json", StringComparison.Ordinal);
        if (Environment.GetEnvironmentVariable("PRISMRAG_UPDATE_GOLDEN") == "1")
        {
            await File.WriteAllTextAsync(golden, actual, TestContext.Current.CancellationToken);
        }

        File.Exists(golden).Should().BeTrue($"{fixture} has a golden chunk file for the {mode} mode; write it with PRISMRAG_UPDATE_GOLDEN=1 and review it");
        Canonical(actual).Should().Be(Canonical(await File.ReadAllTextAsync(golden, TestContext.Current.CancellationToken)), $"{fixture} chunks to its golden chunks in the {mode} mode");
    }

    private static string Canonical(string json) => System.Text.Json.Nodes.JsonNode.Parse(json)!.ToJsonString(_json);
}
