using PrismRag.Abstractions.Documents;
using PrismRag.Conformance;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;

namespace PrismRag.Plugins.Compilation.Tests;

[Trait("Category", "Unit")]
public sealed class GraphCompilerTests
{
    private static readonly DocumentId _first = DocumentId.New();

    private static readonly DocumentId _second = DocumentId.New();

    private static Chunk Of(DocumentId document, int ordinal, string text) => new()
    {
        Id = Chunk.ComputeId(document, ChunkKind.Text, ordinal, text),
        Kind = ChunkKind.Text,
        Ordinal = ordinal,
        Text = text,
        TokenCount = 5,
        Fields = new Dictionary<string, object?>(StringComparer.Ordinal) { ["document_id"] = document.ToString() },
    };

    private static IReadOnlyList<Chunk> First() =>
    [
        Of(_first, 0, "E|Ada Lovelace|person|A mathematician.; E|Analytical Engine|product|A machine.; R|Ada Lovelace|wrote_about|Analytical Engine"),
        Of(_first, 1, "E|ada lovelace|Person|She wrote notes.; E|London|place; R|Ada Lovelace|lived_in|London"),
    ];

    private static IReadOnlyList<Chunk> Second() =>
    [
        Of(_second, 0, "E|Charles Babbage|person|An inventor.; E|Analytical Engine|product; R|Charles Babbage|designed|Analytical Engine"),
    ];

    // A store of one kind's artifacts, as the module keeps them: what a compilation wrote replaces, what it removed goes.
    private sealed class Store
    {
        public Dictionary<string, CompiledArtifact> Artifacts { get; } = new(StringComparer.Ordinal);

        public IReadOnlyList<CompiledEdge> Edges { get; private set; } = [];

        public async Task<(KitCompilationContext Context, CompilationOutcome Outcome)> CompileAsync(IReadOnlyList<Chunk> chunks, CompilationPlan plan, object? settings = null, RuleChatClient? chat = null)
        {
            var context = new KitCompilationContext(WorkspaceId.New(), DatasetId.New(), null, settings is null ? null : System.Text.Json.JsonSerializer.SerializeToElement(settings), chat ?? new RuleChatClient(), chunks, plan) { Stored = [.. Artifacts.Values] };
            var outcome = await new GraphCompiler().CompileAsync(context, TestContext.Current.CancellationToken);
            foreach (var key in context.Deleted)
            {
                Artifacts.Remove(key);
            }

            foreach (var artifact in context.Written)
            {
                Artifacts[artifact.Key] = artifact;
            }

            Edges = context.Edges;
            return (context, outcome);
        }

        public IEnumerable<CompiledArtifact> Entities => Artifacts.Values.Where(artifact => artifact.Key.StartsWith("entity/", StringComparison.Ordinal));

        public CompiledArtifact Entity(string name) => Entities.Single(entity => entity.Title.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Entities_and_relations__carry_their_sources__and_mentions_of_one_entity_are_one()
    {
        var store = new Store();

        await store.CompileAsync(First(), new CompilationPlan([_first], []));

        store.Entities.Select(entity => entity.Title).Should().BeEquivalentTo("Ada Lovelace", "Analytical Engine", "London");
        var ada = store.Entity("Ada Lovelace");
        ada.SourceChunkIds.Should().Equal(First().Select(chunk => chunk.Id), "both chunks mention her");
        ada.Body.Should().Be("A mathematician. She wrote notes.");
        ada.Fields["type"].Should().Be("person");
        store.Edges.Select(edge => (edge.From, edge.Relation, edge.To)).Should().BeEquivalentTo(new[]
        {
            (ada.Key, "wrote_about", store.Entity("Analytical Engine").Key),
            (ada.Key, "lived_in", store.Entity("London").Key),
        });
        store.Edges.Single(edge => edge.Relation == "lived_in").SourceChunkIds.Should().Equal(First()[1].Id);
        store.Artifacts.Keys.Should().Contain(GraphCompiler.ContributionPrefix + _first);
    }

    [Fact]
    public async Task A_new_document__is_merged_into_the_dataset_graph()
    {
        var store = new Store();
        await store.CompileAsync(First(), new CompilationPlan([_first], []));
        var chat = new RuleChatClient();

        await store.CompileAsync(Second(), new CompilationPlan([_second], []), chat: chat);

        chat.Prompts.Should().ContainSingle("only the new document is read");
        store.Entities.Select(entity => entity.Title).Should().BeEquivalentTo("Ada Lovelace", "Analytical Engine", "London", "Charles Babbage");
        store.Entity("Analytical Engine").SourceChunkIds.Should().BeEquivalentTo([First()[0].Id, Second()[0].Id]);
        store.Edges.Should().HaveCount(3);
    }

    [Fact]
    public async Task A_removed_document__takes_away_only_its_contributions()
    {
        var store = new Store();
        await store.CompileAsync(First(), new CompilationPlan([_first], []));
        await store.CompileAsync(Second(), new CompilationPlan([_second], []));

        var (removal, _) = await store.CompileAsync([], new CompilationPlan([], [_second]));

        store.Entities.Select(entity => entity.Title).Should().BeEquivalentTo("Ada Lovelace", "Analytical Engine", "London");
        store.Entity("Analytical Engine").SourceChunkIds.Should().Equal(First()[0].Id);
        store.Edges.Select(edge => edge.Relation).Should().BeEquivalentTo("wrote_about", "lived_in");
        removal.Deleted.Should().Contain([GraphCompiler.ContributionPrefix + _second, EntityResolver.KeyOf("person", "Charles Babbage")]);
    }

    [Fact]
    public async Task A_relation_to_an_entity_that_is_not_one__is_dropped_with_a_warning()
    {
        var store = new Store();
        IReadOnlyList<Chunk> chunks = [Of(_first, 0, "E|Ada Lovelace|person; R|Ada Lovelace|met|Nobody Known")];

        var (_, outcome) = await store.CompileAsync(chunks, new CompilationPlan([_first], []));

        store.Edges.Should().BeEmpty();
        outcome.Warnings.Should().ContainSingle().Which.Code.Should().Be(GraphCompiler.UnresolvedRelationWarning);
    }

    [Fact]
    public async Task The_specifications__limit_the_types__and_reach_the_prompt()
    {
        var store = new Store();
        var chat = new RuleChatClient();
        var settings = new
        {
            entityTypes = new object[] { new { name = "person", description = "A human being", examples = new[] { "Ada Lovelace" } } },
            relationTypes = new object[] { new { name = "wrote_about" } },
        };

        await store.CompileAsync(First(), new CompilationPlan([_first], []), settings, chat);

        store.Entities.Select(entity => entity.Title).Should().Equal("Ada Lovelace");
        store.Edges.Should().BeEmpty("the other end of the relation is not of a type the specification allows");
        chat.Prompts.Should().OnlyContain(prompt => prompt.Contains("- person: A human being (for example Ada Lovelace)", StringComparison.Ordinal) && prompt.Contains("- wrote_about", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Entities_alike_in_meaning__are_one_with_the_embedding_model()
    {
        IReadOnlyList<Chunk> chunks = [Of(_first, 0, "E|Acme Holdings Group|organisation; E|Acme Holdings|organisation")];
        var context = new KitCompilationContext(WorkspaceId.New(), DatasetId.New(), null, System.Text.Json.JsonSerializer.SerializeToElement(new { similarity = 0.5 }), new RuleChatClient(), chunks, null) { Embeddings = new HashEmbeddingGenerator() };

        await new GraphCompiler().CompileAsync(context, TestContext.Current.CancellationToken);

        context.Written.Where(artifact => artifact.Key.StartsWith("entity/", StringComparison.Ordinal)).Should().ContainSingle();
    }
}

public sealed class GraphCompilerFixture() : BuiltinCompilerFixture(new GraphCompiler());

[Trait("Category", "Conformance")]
public sealed class GraphCompilerConformance(GraphCompilerFixture fixture) : CompilerConformanceTests<GraphCompilerFixture>(fixture), IClassFixture<GraphCompilerFixture>;
