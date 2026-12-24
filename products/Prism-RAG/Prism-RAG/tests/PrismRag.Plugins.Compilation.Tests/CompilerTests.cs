using System.Text.Json;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Documents;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;

namespace PrismRag.Plugins.Compilation.Tests;

/// <summary>What the compiler tests share: chunks of a document, and a context over them.</summary>
internal static class Compiling
{
    public static readonly DocumentId Document = DocumentId.New();

    public static Chunk Chunk(int ordinal, string text, string[]? headings = null, int[]? pages = null) => new()
    {
        Id = PrismRag.Abstractions.Documents.Chunk.ComputeId(Document, ChunkKind.Text, ordinal, text),
        Kind = ChunkKind.Text,
        Ordinal = ordinal,
        Text = text,
        HeadingPath = headings ?? [],
        Pages = pages ?? [],
        TokenCount = text.Split(' ').Length,
    };

    public static KitCompilationContext Context(IReadOnlyList<Chunk> chunks, IChatClient? chat, object? settings = null, IEmbeddingGenerator<string, Embedding<float>>? embeddings = null) =>
        new(WorkspaceId.New(), DatasetId.New(), Document, settings is null ? null : JsonSerializer.SerializeToElement(settings), chat, chunks, null) { Embeddings = embeddings };

    public static IReadOnlyList<Chunk> Energy() =>
    [
        Chunk(0, "solar panels convert sunlight into power", ["Solar"], [1]),
        Chunk(1, "solar panels need sunlight and clean glass", ["Solar"], [1]),
        Chunk(2, "solar sunlight panels on every roof", ["Solar"], [2]),
        Chunk(3, "wind turbines spin blades in strong wind", ["Wind"], [3]),
        Chunk(4, "wind blades turbines offshore in the sea", ["Wind"], [3]),
        Chunk(5, "turbines wind blades need steady wind", ["Wind"], [4]),
    ];

    public static string Field(CompiledArtifact artifact, string name) => artifact.Fields.GetValueOrDefault(name) ?? string.Empty;
}

[Trait("Category", "Unit")]
public sealed class ThresholdClustererTests
{
    private static float[] V(params float[] values) => values;

    [Fact]
    public void Similar_vectors__are_grouped()
    {
        var groups = new ThresholdClusterer(0.9, 1).Cluster([V(1, 0, 0), V(0, 1, 0), V(0.99f, 0.05f, 0), V(0.02f, 1, 0)]);

        groups.Should().BeEquivalentTo(new[] { new[] { 0, 2 }, new[] { 1, 3 } }, options => options.WithStrictOrdering());
    }

    [Fact]
    public void The_threshold__is_the_boundary()
    {
        // The cosine of these two is 0.8, as near as floats make it.
        IReadOnlyList<float[]> vectors = [V(1, 0), V(0.8f, 0.6f)];
        var cosine = ThresholdClusterer.Cosine(vectors[0], vectors[1]);

        cosine.Should().BeApproximately(0.8, 1e-6);
        new ThresholdClusterer(cosine, 1).Cluster(vectors).Should().ContainSingle("a similarity equal to the threshold merges");
        new ThresholdClusterer(cosine + 1e-9, 1).Cluster(vectors).Should().HaveCount(2);
    }

    [Fact]
    public void The_target_ratio__bounds_the_number_of_groups()
    {
        var vectors = Enumerable.Range(0, 10).Select(index => { var vector = new float[10]; vector[index] = 1; return vector; }).ToList();

        var groups = new ThresholdClusterer(0.99, 0.3).Cluster(vectors);

        groups.Should().HaveCount(3, "ten unlike vectors at a ratio of 0.3 make at most three groups");
        groups.SelectMany(group => group).Order().Should().Equal(Enumerable.Range(0, 10));
        new ThresholdClusterer(0.5, 0.3).MostGroups(1).Should().Be(1);
    }

    [Fact]
    public void A_vector_like_no_other__stays_alone__one_is_one_group__and_none_is_none()
    {
        var groups = new ThresholdClusterer(0.9, 1).Cluster([V(1, 0, 0), V(0.98f, 0.1f, 0), V(0, 0, 1)]);

        groups.Should().BeEquivalentTo(new[] { new[] { 0, 1 }, new[] { 2 } }, options => options.WithStrictOrdering());
        new ThresholdClusterer(0.9, 1).Cluster([V(1, 2)]).Should().BeEquivalentTo(new[] { new[] { 0 } });
        new ThresholdClusterer(0.9, 1).Cluster([]).Should().BeEmpty();
        ThresholdClusterer.Cosine(V(0, 0), V(1, 0)).Should().Be(0);
    }

    [Fact]
    public void The_groups__are_the_same_for_the_same_input()
    {
        // Fixed but scattered values, from the sine of each position.
        var vectors = Enumerable.Range(0, 40).Select(row => Enumerable.Range(0, 8).Select(column => (float)Math.Abs(Math.Sin((row * 8) + column + 1))).ToArray()).ToList();
        var clusterer = new ThresholdClusterer(0.95, 0.25);

        clusterer.Cluster(vectors).Should().BeEquivalentTo(clusterer.Cluster(vectors), options => options.WithStrictOrdering());
    }

    [Fact]
    public void Settings_out_of_range__are_refused()
    {
        FluentActions.Invoking(() => new ThresholdClusterer(1.5, 0.5)).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => new ThresholdClusterer(0.5, 0)).Should().Throw<ArgumentOutOfRangeException>();
        FluentActions.Invoking(() => new ThresholdClusterer(0.5, 1.1)).Should().Throw<ArgumentOutOfRangeException>();
    }
}

[Trait("Category", "Unit")]
public sealed class TreeCompilerTests
{
    private static async Task<KitCompilationContext> CompileAsync(IReadOnlyList<Chunk> chunks, RuleChatClient chat, object? settings = null)
    {
        var context = Compiling.Context(chunks, chat, settings ?? new { threshold = 0.3, ratio = 0.5 }, new HashEmbeddingGenerator());
        await new TreeCompiler().CompileAsync(context, TestContext.Current.CancellationToken);
        return context;
    }

    [Fact]
    public async Task It_builds_levels_until_one_root()
    {
        var chat = new RuleChatClient();

        var context = await CompileAsync(Compiling.Energy(), chat);

        var levelOne = context.Written.Where(artifact => Compiling.Field(artifact, "level") == "1").ToList();
        var root = context.Written.Single(artifact => Compiling.Field(artifact, CompiledRecords.Field) == "summary");
        levelOne.Should().HaveCount(2, "the solar and the wind chunks are two groups");
        levelOne.Select(artifact => artifact.SourceChunkIds.Count).Should().Equal(3, 3);
        levelOne.Should().OnlyContain(artifact => Compiling.Field(artifact, "parent") == root.Key && Compiling.Field(artifact, CompiledRecords.Field) == "tree_node");
        Compiling.Field(root, "level").Should().Be("2");
        Compiling.Field(root, "parent").Should().BeEmpty();
        Compiling.Field(root, "children").Split(',').Should().BeEquivalentTo(levelOne.Select(artifact => artifact.Key));
        root.SourceChunkIds.Should().Equal(Compiling.Energy().Select(chunk => chunk.Id), "the root cites every chunk, in reading order");
        root.Title.Should().StartWith("Level 2: Summary of");
    }

    [Fact]
    public async Task At_the_maximum_depth__it_stops_without_a_root()
    {
        var context = await CompileAsync(Compiling.Energy(), new RuleChatClient(), new { threshold = 0.99, ratio = 0.5, maxDepth = 1 });

        context.Written.Should().HaveCount(3, "six unlike chunks at a ratio of 0.5 make three groups, and the tree stops at one level");
        context.Written.Should().OnlyContain(artifact => Compiling.Field(artifact, CompiledRecords.Field) == "tree_node" && Compiling.Field(artifact, "parent") == string.Empty);
    }

    [Fact]
    public async Task A_level_with_nothing_alike__is_summarised_as_one()
    {
        var context = await CompileAsync([Compiling.Chunk(0, "alpha beta"), Compiling.Chunk(1, "gamma delta")], new RuleChatClient(), new { threshold = 0.99, ratio = 1 });

        context.Written.Should().ContainSingle().Which.Fields[CompiledRecords.Field].Should().Be("summary");
    }

    [Fact]
    public async Task Summaries__keep_within_the_token_limit__and_the_rules_and_prompt_are_used()
    {
        var chat = new RuleChatClient { Summary = string.Join(' ', Enumerable.Repeat("word", 2000)) };

        var context = await CompileAsync(Compiling.Energy(), chat, new { threshold = 0.3, ratio = 0.5, maxTokens = 32, globalRules = "Write in British English.", prompt = "Summarise the passages in {{ words }} words. {{ rules }}\nPassages:\n{{ passages }}" });

        context.Written.Should().OnlyContain(artifact => artifact.Body.Length <= 32 * 4);
        chat.Prompts.Should().OnlyContain(prompt => prompt.Contains("Follow these rules as well: Write in British English.", StringComparison.Ordinal) && prompt.Contains("in 24 words", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Claims__carry_their_quote_and_chunk__and_one_whose_quote_is_not_in_its_passage_is_dropped()
    {
        var chunks = Compiling.Energy();

        var context = Compiling.Context(chunks, new RuleChatClient { InventsAClaim = true }, new { threshold = 0.3, ratio = 0.5, claims = true }, new HashEmbeddingGenerator());
        var outcome = await new TreeCompiler().CompileAsync(context, TestContext.Current.CancellationToken);

        var claims = context.Written.Where(artifact => Compiling.Field(artifact, CompiledRecords.Field) == "claim").ToList();
        claims.Should().HaveCount(6, "one claim per chunk; the invented ones are dropped");
        claims.Should().OnlyContain(claim => claim.SourceChunkIds.Count == 1 && Compiling.Field(claim, "chunk_id") == claim.SourceChunkIds[0]
            && chunks.Single(chunk => chunk.Id == claim.SourceChunkIds[0]).Text.StartsWith(Compiling.Field(claim, "quote"), StringComparison.Ordinal));
        outcome.Warnings.Should().HaveCount(2).And.OnlyContain(warning => warning.Code == TreeCompiler.UnsupportedClaimWarning);
    }

    [Fact]
    public async Task Re_chunking__emits_a_leaf_record_per_group_of_chunks()
    {
        var context = await CompileAsync(Compiling.Energy(), new RuleChatClient(), new { threshold = 0.3, ratio = 0.5, rechunk = true });

        var leaves = context.Written.Where(artifact => Compiling.Field(artifact, "leaf") == "true").ToList();
        leaves.Should().HaveCount(2);
        leaves[0].Body.Should().Be(string.Join("\n\n", Compiling.Energy().Take(3).Select(chunk => chunk.Text)));
        leaves.Should().OnlyContain(leaf => Compiling.Field(leaf, CompiledRecords.Field) == "tree_node");
    }

    [Fact]
    public async Task Without_chunks_it_writes_nothing__and_without_its_models_it_refuses()
    {
        var empty = Compiling.Context([Compiling.Chunk(0, "   ")], null);
        var noChat = Compiling.Context(Compiling.Energy(), null, null, new HashEmbeddingGenerator());
        var noEmbeddings = Compiling.Context(Compiling.Energy(), new RuleChatClient());

        (await new TreeCompiler().CompileAsync(empty, TestContext.Current.CancellationToken)).ArtifactsWritten.Should().Be(0);
        await FluentActions.Awaiting(() => new TreeCompiler().CompileAsync(noChat, TestContext.Current.CancellationToken)).Should().ThrowAsync<InvalidOperationException>().WithMessage("*chat model*");
        await FluentActions.Awaiting(() => new TreeCompiler().CompileAsync(noEmbeddings, TestContext.Current.CancellationToken)).Should().ThrowAsync<InvalidOperationException>().WithMessage("*embedding model*");
    }

    [Fact]
    public async Task A_second_run__asks_the_model_nothing_it_was_asked_before()
    {
        var chat = new RuleChatClient();
        var context = Compiling.Context(Compiling.Energy(), chat, new { threshold = 0.3, ratio = 0.5 }, new HashEmbeddingGenerator());

        await new TreeCompiler().CompileAsync(context, TestContext.Current.CancellationToken);
        var asked = chat.Prompts.Count;
        await new TreeCompiler().CompileAsync(context, TestContext.Current.CancellationToken);

        chat.Prompts.Should().HaveCount(asked, "the answers were cached by their prompts");
    }
}

[Trait("Category", "Unit")]
public sealed class PageIndexCompilerTests
{
    private static IReadOnlyList<Chunk> Report() =>
    [
        Compiling.Chunk(0, "the report covers the year", [], [1]),
        Compiling.Chunk(1, "sales grew in spring", ["Sales"], [2]),
        Compiling.Chunk(2, "europe sold most", ["Sales", "Regions"], [3]),
        Compiling.Chunk(3, "asia sold less", ["Sales", "Regions", "Asia"], [4, 5]),
        Compiling.Chunk(4, "costs fell", ["Costs"], [6]),
    ];

    private static async Task<(KitCompilationContext Context, RuleChatClient Chat)> CompileAsync(object? settings = null)
    {
        var chat = new RuleChatClient();
        var context = Compiling.Context(Report(), chat, settings);
        await new PageIndexCompiler().CompileAsync(context, TestContext.Current.CancellationToken);
        return (context, chat);
    }

    [Fact]
    public async Task The_nodes__follow_the_headings()
    {
        var (context, _) = await CompileAsync();

        var byPath = context.Written.ToDictionary(artifact => Compiling.Field(artifact, "path"), StringComparer.Ordinal);
        byPath.Keys.Should().BeEquivalentTo("", "Sales", "Sales > Regions", "Sales > Regions > Asia", "Costs");
        Compiling.Field(byPath["Sales > Regions"], "parent").Should().Be(byPath["Sales"].Key);
        Compiling.Field(byPath["Sales"], "parent").Should().Be(byPath[""].Key);
        byPath[""].Title.Should().Be(PageIndexCompiler.RootTitle);
        Compiling.Field(byPath[""], CompiledRecords.Field).Should().Be("summary");
        Compiling.Field(byPath["Costs"], CompiledRecords.Field).Should().Be("tree_node");
        byPath["Sales"].SourceChunkIds.Should().Equal(Report().Skip(1).Take(3).Select(chunk => chunk.Id));
    }

    [Fact]
    public async Task A_page_range__covers_its_children()
    {
        var (context, _) = await CompileAsync();

        var byPath = context.Written.ToDictionary(artifact => Compiling.Field(artifact, "path"), StringComparer.Ordinal);
        (Compiling.Field(byPath["Sales"], "first_page"), Compiling.Field(byPath["Sales"], "last_page")).Should().Be(("2", "5"));
        (Compiling.Field(byPath["Sales > Regions > Asia"], "first_page"), Compiling.Field(byPath["Sales > Regions > Asia"], "last_page")).Should().Be(("4", "5"));
        (Compiling.Field(byPath[""], "first_page"), Compiling.Field(byPath[""], "last_page")).Should().Be(("1", "6"));
    }

    [Fact]
    public async Task Summaries__are_made_bottom_up()
    {
        var (_, chat) = await CompileAsync();

        var prompts = chat.Prompts.ToList();
        var titles = prompts.Select(prompt => prompt.Split('"')[1]).ToList();
        titles.Should().Equal("Asia", "Regions", "Sales", "Costs", PageIndexCompiler.RootTitle);
        prompts[1].Should().Contain("Asia: Summary of asia sold less", "a section is summarised from its sub-sections' summaries");
        prompts[4].Should().Contain("the report covers the year").And.Contain("Sales: Summary of");
    }

    [Fact]
    public async Task The_deepest_headings__are_folded_into_their_parent_at_the_maximum_depth()
    {
        var (context, _) = await CompileAsync(new { maxDepth = 1 });

        context.Written.Select(artifact => Compiling.Field(artifact, "path")).Should().BeEquivalentTo("", "Sales", "Costs");
        context.Written.Single(artifact => artifact.Title == "Sales").SourceChunkIds.Should().HaveCount(3);
    }

    [Fact]
    public async Task Without_chunks_it_writes_nothing__and_without_a_chat_model_it_refuses()
    {
        (await new PageIndexCompiler().CompileAsync(Compiling.Context([], null), TestContext.Current.CancellationToken)).ArtifactsWritten.Should().Be(0);
        await FluentActions.Awaiting(() => new PageIndexCompiler().CompileAsync(Compiling.Context(Report(), null), TestContext.Current.CancellationToken)).Should().ThrowAsync<InvalidOperationException>();
    }
}

[Trait("Category", "Unit")]
public sealed class MindMapCompilerTests
{
    private static JsonElement Map(KitCompilationContext context) => JsonDocument.Parse(context.Written.Single().Body).RootElement;

    private static IEnumerable<string> Labels(JsonElement topic) => topic.GetProperty("children").EnumerateArray().Select(child => child.GetProperty("label").GetString()!);

    [Fact]
    public async Task The_map__has_a_single_root()
    {
        var context = Compiling.Context(Compiling.Energy(), new RuleChatClient());

        var outcome = await new MindMapCompiler().CompileAsync(context, TestContext.Current.CancellationToken);

        outcome.ArtifactsWritten.Should().Be(1);
        var root = Map(context);
        root.GetProperty("label").GetString().Should().Be("All about solar");
        context.Written.Single().Key.Should().Be(MindMapCompiler.Key);
        context.Written.Single().SourceChunkIds.Should().HaveCount(6);
        Labels(root).Should().Equal("solar", "wind", "turbines");
    }

    [Fact]
    public async Task Duplicate_topics__are_merged__by_label_and_by_meaning()
    {
        var chunks = new[]
        {
            Compiling.Chunk(0, "Storage batteries keep power", ["One"]),
            Compiling.Chunk(1, "storage. tanks keep heat", ["Two"]),
            Compiling.Chunk(2, "Batteries storage again", ["Three"]),
        };
        var byLabel = Compiling.Context(chunks, new RuleChatClient(), new { batch = 1 });
        var byMeaning = Compiling.Context(chunks, new RuleChatClient(), new { batch = 1, similarity = 0.5 }, new HashEmbeddingGenerator());

        await new MindMapCompiler().CompileAsync(byLabel, TestContext.Current.CancellationToken);
        await new MindMapCompiler().CompileAsync(byMeaning, TestContext.Current.CancellationToken);

        var labelled = Map(byLabel);
        Labels(labelled).Should().Equal("Storage", "Batteries");
        var storage = labelled.GetProperty("children")[0];
        storage.GetProperty("sources").GetArrayLength().Should().Be(2, "the two sections' storage topics are one");
        Labels(storage).Should().Equal("batteries", "tanks");
        MindMapCompiler.Normalise(" Storage, & co. ").Should().Be("STORAGE CO");
        Map(byMeaning).GetProperty("children").GetArrayLength().Should().BeLessThanOrEqualTo(2);
    }

    [Fact]
    public async Task The_map__is_cut_at_the_maximum_depth()
    {
        var shallow = Compiling.Context(Compiling.Energy(), new RuleChatClient(), new { maxDepth = 2 });
        var deep = Compiling.Context(Compiling.Energy(), new RuleChatClient(), new { maxDepth = 4 });

        await new MindMapCompiler().CompileAsync(shallow, TestContext.Current.CancellationToken);
        await new MindMapCompiler().CompileAsync(deep, TestContext.Current.CancellationToken);

        Map(shallow).GetProperty("children").EnumerateArray().Should().OnlyContain(topic => topic.GetProperty("children").GetArrayLength() == 0);
        Map(deep).GetProperty("children")[0].GetProperty("children")[0].GetProperty("children").GetArrayLength().Should().BeGreaterThan(0, "the third level is kept at a depth of four");
        int.Parse(deep.Written.Single().Fields["topics"], System.Globalization.CultureInfo.InvariantCulture).Should().BeGreaterThan(int.Parse(shallow.Written.Single().Fields["topics"], System.Globalization.CultureInfo.InvariantCulture));
    }

    [Fact]
    public async Task An_answer_that_is_not_json__is_warned_of__and_the_map_has_only_its_root()
    {
        var context = Compiling.Context(Compiling.Energy(), new RuleChatClient { BreaksTopics = true });

        var outcome = await new MindMapCompiler().CompileAsync(context, TestContext.Current.CancellationToken);

        outcome.Warnings.Should().NotBeEmpty().And.OnlyContain(warning => warning.Code == CompilerCalls.MalformedWarning);
        Map(context).GetProperty("label").GetString().Should().Be("Document");
        Labels(Map(context)).Should().BeEmpty();
        (await new MindMapCompiler().CompileAsync(Compiling.Context([], null), TestContext.Current.CancellationToken)).ArtifactsWritten.Should().Be(0);
    }
}

/// <summary>A compiler of the plugin with the rule model and hash embeddings, for <c>TCK-COMPILER</c>.</summary>
public abstract class BuiltinCompilerFixture(IKnowledgeCompiler compiler, object? settings = null) : CompilerFixture
{
    public override IKnowledgeCompiler Compiler { get; } = compiler;

    public override JsonElement? Settings { get; } = settings is null ? null : JsonSerializer.SerializeToElement(settings);

    public override IChatClient? ChatModel { get; } = new RuleChatClient();

    public override IEmbeddingGenerator<string, Embedding<float>>? EmbeddingModel { get; } = new HashEmbeddingGenerator();
}

public sealed class TreeCompilerFixture() : BuiltinCompilerFixture(new TreeCompiler(), new { claims = true, rechunk = true });

public sealed class PageIndexCompilerFixture() : BuiltinCompilerFixture(new PageIndexCompiler());

public sealed class MindMapCompilerFixture() : BuiltinCompilerFixture(new MindMapCompiler());

[Trait("Category", "Conformance")]
public sealed class TreeCompilerConformance(TreeCompilerFixture fixture) : CompilerConformanceTests<TreeCompilerFixture>(fixture), IClassFixture<TreeCompilerFixture>;

[Trait("Category", "Conformance")]
public sealed class PageIndexCompilerConformance(PageIndexCompilerFixture fixture) : CompilerConformanceTests<PageIndexCompilerFixture>(fixture), IClassFixture<PageIndexCompilerFixture>;

[Trait("Category", "Conformance")]
public sealed class MindMapCompilerConformance(MindMapCompilerFixture fixture) : CompilerConformanceTests<MindMapCompilerFixture>(fixture), IClassFixture<MindMapCompilerFixture>;
