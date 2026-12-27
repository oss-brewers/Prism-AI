using System.Text.Json;
using PrismRag.Abstractions.Documents;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;

namespace PrismRag.Plugins.Compilation.Tests;

/// <summary>A store of one kind's artifacts for a dataset-scope compiler, as the module keeps them.</summary>
internal sealed class KindStore(IKnowledgeCompiler compiler)
{
    public Dictionary<string, CompiledArtifact> Artifacts { get; } = new(StringComparer.Ordinal);

    public IReadOnlyList<CompiledEdge> Edges { get; private set; } = [];

    public static Chunk Of(DocumentId document, int ordinal, string text) => new()
    {
        Id = Chunk.ComputeId(document, ChunkKind.Text, ordinal, text),
        Kind = ChunkKind.Text,
        Ordinal = ordinal,
        Text = text,
        HeadingPath = [],
        TokenCount = 5,
        Fields = new Dictionary<string, object?>(StringComparer.Ordinal) { ["document_id"] = document.ToString() },
    };

    public async Task<(KitCompilationContext Context, CompilationOutcome Outcome)> CompileAsync(IReadOnlyList<Chunk> chunks, CompilationPlan plan, RuleChatClient chat, object? settings = null, bool embeddings = false)
    {
        var context = new KitCompilationContext(WorkspaceId.New(), DatasetId.New(), null, settings is null ? null : JsonSerializer.SerializeToElement(settings), chat, chunks, plan)
        {
            Stored = [.. Artifacts.Values],
            Embeddings = embeddings ? new HashEmbeddingGenerator() : null,
        };
        var outcome = await compiler.CompileAsync(context, TestContext.Current.CancellationToken);
        foreach (var key in context.Deleted)
        {
            Artifacts.Remove(key);
        }

        // The store keeps a manual artifact unless the compilation regenerates.
        foreach (var artifact in context.Written.Where(artifact => !(Artifacts.TryGetValue(artifact.Key, out var kept) && kept.Manual && !plan.Regenerate)))
        {
            Artifacts[artifact.Key] = artifact;
        }

        Edges = context.Edges;
        return (context, outcome);
    }

    public IEnumerable<CompiledArtifact> Prefixed(string prefix) => Artifacts.Values.Where(artifact => artifact.Key.StartsWith(prefix, StringComparison.Ordinal));
}

[Trait("Category", "Unit")]
public sealed class WikiDirtyTrackerTests
{
    private static readonly WikiPagePlan _warranty = new("wiki/warranty", "Warranty", null, ["WARRANTY"]);

    private static readonly WikiPagePlan _refunds = new("wiki/refunds", "Refunds", null, ["REFUNDS"]);

    private static WikiTopic Topic(string name, params (string Statement, string Source)[] claims) => new(name, string.Empty, [.. claims.Select(claim => new WikiClaim(claim.Statement, claim.Source))]);

    private static Dictionary<string, CompiledArtifact> Written(params (WikiPagePlan Page, string Hash)[] pages) =>
        pages.ToDictionary(page => page.Page.Slug, page => new CompiledArtifact { Key = page.Page.Slug, Title = page.Page.Title, Body = "x", Fields = new Dictionary<string, string> { ["contributions"] = page.Hash } }, StringComparer.Ordinal);

    [Fact]
    public void A_new_document__marks_only_the_pages_it_contributes_to()
    {
        var warranty = WikiDirtyTracker.HashOf(_warranty, [Topic("Warranty", ("Two years.", "c1"))]);
        var refunds = WikiDirtyTracker.HashOf(_refunds, [Topic("Refunds", ("Thirty days.", "c2"))]);
        var stored = Written((_warranty, warranty), (_refunds, refunds));

        var withNew = WikiDirtyTracker.HashOf(_warranty, [Topic("Warranty", ("Two years.", "c1")), Topic("Warranty", ("Three years for parts.", "c9"))]);

        WikiDirtyTracker.Dirty(new Dictionary<string, string> { [_warranty.Slug] = withNew, [_refunds.Slug] = refunds }, stored).Should().BeEquivalentTo([_warranty.Slug]);
    }

    [Fact]
    public void An_unchanged_document__marks_none__and_the_order_of_claims_does_not_matter()
    {
        var hash = WikiDirtyTracker.HashOf(_warranty, [Topic("Warranty", ("A.", "c1"), ("B.", "c2"))]);
        var reordered = WikiDirtyTracker.HashOf(_warranty, [Topic("Warranty", ("B.", "c2")), Topic("Warranty", ("A.", "c1"))]);

        reordered.Should().Be(hash);
        WikiDirtyTracker.Dirty(new Dictionary<string, string> { [_warranty.Slug] = hash }, Written((_warranty, hash))).Should().BeEmpty();
    }

    [Fact]
    public void A_removed_document__marks_its_pages__and_a_page_not_written_is_dirty()
    {
        var both = WikiDirtyTracker.HashOf(_warranty, [Topic("Warranty", ("A.", "c1"), ("B.", "d1"))]);
        var withoutSecond = WikiDirtyTracker.HashOf(_warranty, [Topic("Warranty", ("A.", "c1"))]);

        WikiDirtyTracker.Dirty(new Dictionary<string, string> { [_warranty.Slug] = withoutSecond, [_refunds.Slug] = "any" }, Written((_warranty, both))).Should().BeEquivalentTo([_warranty.Slug, _refunds.Slug]);
    }
}

[Trait("Category", "Unit")]
public sealed class WikiBlueprintPlannerTests
{
    private static KitCompilationContext Context(RuleChatClient chat) => Compiling.Context([], chat);

    private static Dictionary<string, string> Topics(params string[] names) => names.ToDictionary(EntityResolver.Normalise, name => name, StringComparer.Ordinal);

    [Fact]
    public async Task Slugs__are_stable_across_runs()
    {
        var chat = new RuleChatClient();
        var first = await WikiBlueprintPlanner.PlanAsync(Context(chat), chat, new WikiBlueprint([]), Topics("Warranty Terms", "Refunds"), 3, TestContext.Current.CancellationToken);
        var second = await WikiBlueprintPlanner.PlanAsync(Context(chat), chat, first, Topics("Warranty Terms", "Refunds"), 3, TestContext.Current.CancellationToken);

        first.Pages.Select(page => page.Slug).Should().Equal("wiki/refunds", "wiki/warranty-terms");
        second.Should().BeEquivalentTo(first);
        chat.Prompts.Should().ContainSingle("a second run with no new topic asks the model nothing");
        WikiBlueprintPlanner.SlugOf("  Warranty: Terms & Conditions ").Should().Be("wiki/warranty-terms-conditions");
        WikiBlueprintPlanner.SlugOf("!!").Should().Be("wiki/page");
    }

    [Fact]
    public async Task A_new_topic__adds_a_page__under_the_parent_the_model_names()
    {
        var chat = new RuleChatClient { Parent = "Refunds" };
        var before = new WikiBlueprint([new WikiPagePlan("wiki/refunds", "Refunds", null, ["REFUNDS"])]);

        var after = await WikiBlueprintPlanner.PlanAsync(Context(chat), chat, before, Topics("Refunds", "Store credit"), 3, TestContext.Current.CancellationToken);

        after.Pages.Should().HaveCount(2);
        after.Pages[1].Should().BeEquivalentTo(new WikiPagePlan("wiki/store-credit", "Store credit", "wiki/refunds", ["STORE CREDIT"]));
        chat.Prompts.Single().Should().Contain("- Refunds").And.Contain("New topics:\n- Store credit");
    }

    [Fact]
    public async Task The_hierarchy__keeps_to_its_depth_limit__and_a_topic_the_model_leaves_out_has_a_page_of_its_own()
    {
        var chat = new RuleChatClient { BreaksTopics = true };
        var deep = new WikiBlueprint(
        [
            new WikiPagePlan("wiki/a", "A", null, ["A"]),
            new WikiPagePlan("wiki/b", "B", "wiki/a", ["B"]),
            new WikiPagePlan("wiki/c", "C", "wiki/b", ["C"]),
        ]);

        var limited = await WikiBlueprintPlanner.PlanAsync(Context(chat), chat, deep, Topics("A", "B", "C", "D"), 2, TestContext.Current.CancellationToken);

        limited.Pages.Single(page => page.Slug == "wiki/c").Parent.Should().Be("wiki/a", "a third level goes under the deepest page the limit allows");
        limited.Pages.Single(page => page.Slug == "wiki/d").Parent.Should().BeNull();
        limited.Pages.Max(page => limited.Depth(page.Slug)).Should().Be(2);
    }
}

[Trait("Category", "Unit")]
public sealed class WikiPageWriterTests
{
    private static readonly DocumentId _document = DocumentId.New();

    private static IReadOnlyList<Chunk> Contracts() =>
    [
        KindStore.Of(_document, 0, "T|Warranty|The warranty lasts two years.; T|Refunds|Refunds take thirty days."),
        KindStore.Of(_document, 1, "T|Warranty|Parts are covered for three years."),
    ];

    [Fact]
    public async Task A_page__carries_the_documents_it_rests_on__whose_access_decides_who_may_read_its_record()
    {
        var store = new KindStore(new WikiCompiler());

        await store.CompileAsync(Contracts(), new CompilationPlan([_document], []), new RuleChatClient());

        store.Artifacts["wiki/warranty"].Fields[CompiledRecords.SourceDocuments].Should().Be(_document.ToString());
    }

    [Fact]
    public async Task Citations_to_source_chunks__and_links_to_existing_pages__are_kept()
    {
        var store = new KindStore(new WikiCompiler());

        await store.CompileAsync(Contracts(), new CompilationPlan([_document], []), new RuleChatClient());

        var warranty = store.Artifacts["wiki/warranty"];
        warranty.SourceChunkIds.Should().Equal(Contracts()[0].Id, Contracts()[1].Id);
        warranty.Body.Should().Contain("[1]").And.Contain("[2]").And.Contain("[[Refunds]]").And.Contain("Nowhere Page").And.NotContain("[[Nowhere Page]]");
        warranty.Fields["links"].Should().Be("wiki/refunds");
        store.Edges.Should().ContainSingle(edge => edge.From == "wiki/warranty" && edge.To == "wiki/refunds" && edge.Relation == "links_to");
    }

    [Fact]
    public async Task A_manual_page__is_left_untouched__unless_a_regeneration_is_asked_for()
    {
        var store = new KindStore(new WikiCompiler());
        await store.CompileAsync(Contracts(), new CompilationPlan([_document], []), new RuleChatClient());
        store.Artifacts["wiki/warranty"] = store.Artifacts["wiki/warranty"] with { Body = "Edited by hand.", Manual = true, Fields = new Dictionary<string, string> { ["contributions"] = "old" } };
        var chat = new RuleChatClient();

        await store.CompileAsync([], new CompilationPlan([], []), chat);
        var kept = store.Artifacts["wiki/warranty"].Body;
        await store.CompileAsync([], new CompilationPlan([], []) { Regenerate = true }, chat);

        kept.Should().Be("Edited by hand.");
        chat.Prompts.Should().HaveCount(2, "only the regeneration writes the pages, both of them");
        store.Artifacts["wiki/warranty"].Body.Should().StartWith("Warranty.");
    }
}

[Trait("Category", "Unit")]
public sealed class WikiCompilerIncrementalTests
{
    private static readonly DocumentId _first = DocumentId.New();

    private static readonly DocumentId _second = DocumentId.New();

    private static int PagesWritten(RuleChatClient chat) => chat.Prompts.Count(prompt => prompt.StartsWith("Write the wiki page", StringComparison.Ordinal));

    [Fact]
    public async Task Adding_a_document__rewrites_only_the_pages_it_changes()
    {
        var store = new KindStore(new WikiCompiler());
        await store.CompileAsync([KindStore.Of(_first, 0, "T|Warranty|Two years.; T|Refunds|Thirty days.")], new CompilationPlan([_first], []), new RuleChatClient());
        var chat = new RuleChatClient();

        await store.CompileAsync([KindStore.Of(_second, 0, "T|Warranty|Parts for three years.; T|Delivery|Within a week.")], new CompilationPlan([_second], []), chat);

        PagesWritten(chat).Should().Be(2, "the warranty page changed and the delivery page is new; the refunds page is as it was");
        store.Prefixed("wiki/").Select(page => page.Key).Should().BeEquivalentTo("wiki/warranty", "wiki/refunds", "wiki/delivery");
        store.Artifacts["wiki/warranty"].SourceChunkIds.Should().HaveCount(2);
    }

    [Fact]
    public async Task Removing_a_document__removes_its_orphan_pages_and_updates_the_others()
    {
        var store = new KindStore(new WikiCompiler());
        await store.CompileAsync([KindStore.Of(_first, 0, "T|Warranty|Two years.")], new CompilationPlan([_first], []), new RuleChatClient());
        await store.CompileAsync([KindStore.Of(_second, 0, "T|Warranty|Parts for three years.; T|Delivery|Within a week.")], new CompilationPlan([_second], []), new RuleChatClient());
        var chat = new RuleChatClient();

        var (context, _) = await store.CompileAsync([], new CompilationPlan([], [_second]), chat);

        store.Prefixed("wiki/").Select(page => page.Key).Should().Equal("wiki/warranty");
        store.Artifacts["wiki/warranty"].SourceChunkIds.Should().ContainSingle();
        context.Deleted.Should().Contain(["wiki/delivery", WikiCompiler.ContributionPrefix + _second]);
        PagesWritten(chat).Should().Be(1);
        JsonElement.Parse(store.Artifacts[WikiCompiler.BlueprintKey].Body).GetProperty("pages").GetArrayLength().Should().Be(1);
    }

    [Fact]
    public async Task A_dataset_with_nothing_to_say__has_no_pages()
    {
        var store = new KindStore(new WikiCompiler());

        var (context, outcome) = await store.CompileAsync([], new CompilationPlan([], []), new RuleChatClient { BreaksTopics = true });

        store.Prefixed("wiki/").Should().BeEmpty();
        outcome.ArtifactsWritten.Should().Be(1, "the empty blueprint");
        context.Edges.Should().BeEmpty();
    }
}

[Trait("Category", "Unit")]
public sealed class SkillsCompilerTests
{
    private static IReadOnlyList<Chunk> Library(out IReadOnlyList<DocumentId> documents)
    {
        documents = [.. Enumerable.Range(0, 6).Select(_ => DocumentId.New())];
        string[] texts = ["solar panels sunlight power", "solar panels roofs sunlight", "solar sunlight cells power", "wind turbines blades sea", "wind turbines blades power", "wind blades turbines farms"];
        return [.. documents.Select((document, index) => KindStore.Of(document, 0, texts[index]))];
    }

    private static IEnumerable<CompiledArtifact> Descend(KindStore store, string key)
    {
        var node = store.Artifacts[key];
        yield return node;
        foreach (var child in node.Fields["children"].Split(',', StringSplitOptions.RemoveEmptyEntries).SelectMany(child => Descend(store, child)))
        {
            yield return child;
        }
    }

    [Fact]
    public async Task Every_document__is_reachable_from_the_root__and_every_level_has_a_summary()
    {
        var store = new KindStore(new SkillsCompiler());
        var chunks = Library(out var documents);

        await store.CompileAsync(chunks, new CompilationPlan([.. documents], []), new RuleChatClient(), new { threshold = 0.3, ratio = 0.5 }, embeddings: true);

        var reached = Descend(store, SkillsCompiler.RootKey).ToList();
        reached.Where(node => node.Key.StartsWith(SkillsCompiler.DocumentPrefix, StringComparison.Ordinal)).Select(node => node.Fields["document_id"]).Should().BeEquivalentTo(documents.Select(document => document.ToString()));
        reached.Should().OnlyContain(node => node.Body.Length > 0);
        var directories = reached.Where(node => node.Key.StartsWith("skills/dir/", StringComparison.Ordinal)).ToList();
        directories.Should().NotBeEmpty("alike documents are grouped below the root");
        directories.Should().OnlyContain(directory => directory.Fields["children"].Split(',').Length > 1);
        store.Artifacts[SkillsCompiler.RootKey].Title.Should().StartWith("Directory of");
        store.Artifacts.Values.Where(node => node.Key != SkillsCompiler.RootKey).Should().OnlyContain(node => node.Fields["parent"].Length > 0);
        store.Prefixed(SkillsCompiler.DocumentPrefix).Should().OnlyContain(leaf => leaf.Fields["page_index"] == "section/");
    }

    [Fact]
    public async Task A_rebuild__is_the_same__and_asks_the_model_nothing_new()
    {
        var store = new KindStore(new SkillsCompiler());
        var chunks = Library(out var documents);
        var chat = new RuleChatClient();
        await store.CompileAsync(chunks, new CompilationPlan([.. documents], []), chat, new { threshold = 0.3, ratio = 0.5 }, embeddings: true);
        var before = store.Artifacts.ToDictionary(entry => entry.Key, entry => entry.Value.Body, StringComparer.Ordinal);
        var asked = chat.Prompts.Count;

        await store.CompileAsync([], new CompilationPlan([], []), chat, new { threshold = 0.3, ratio = 0.5 }, embeddings: true);

        store.Artifacts.ToDictionary(entry => entry.Key, entry => entry.Value.Body, StringComparer.Ordinal).Should().BeEquivalentTo(before);
        chat.Prompts.Skip(asked).Should().OnlyContain(prompt => prompt.Contains("this directory", StringComparison.Ordinal), "the documents' summaries are kept; only the directories are summarised again, as the cache lives with the store");
    }

    [Fact]
    public async Task Without_an_embedding_model_the_documents_are_grouped_in_order__and_a_removed_document_leaves_the_tree()
    {
        var store = new KindStore(new SkillsCompiler());
        var chunks = Library(out var documents);
        await store.CompileAsync(chunks, new CompilationPlan([.. documents], []), new RuleChatClient(), new { ratio = 0.5 });

        await store.CompileAsync([], new CompilationPlan([], [documents[0]]), new RuleChatClient(), new { ratio = 0.5 });
        await store.CompileAsync([], new CompilationPlan([], [.. documents.Skip(1)]), new RuleChatClient());

        store.Artifacts.Should().BeEmpty("a dataset without documents has no directory");
    }
}

public sealed class WikiCompilerFixture() : BuiltinCompilerFixture(new WikiCompiler());

public sealed class SkillsCompilerFixture() : BuiltinCompilerFixture(new SkillsCompiler(), new { threshold = 0.3 });

[Trait("Category", "Conformance")]
public sealed class WikiCompilerConformance(WikiCompilerFixture fixture) : CompilerConformanceTests<WikiCompilerFixture>(fixture), IClassFixture<WikiCompilerFixture>;

[Trait("Category", "Conformance")]
public sealed class SkillsCompilerConformance(SkillsCompilerFixture fixture) : CompilerConformanceTests<SkillsCompilerFixture>(fixture), IClassFixture<SkillsCompilerFixture>;
