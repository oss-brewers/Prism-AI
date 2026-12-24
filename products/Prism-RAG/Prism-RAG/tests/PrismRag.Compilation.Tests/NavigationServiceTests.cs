using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Compilation.Application;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Domain;
using PrismRag.Compilation.Infrastructure;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Tests;

[Trait("Category", "Component")]
public sealed class NavigationServiceTests
{
    private static readonly DocumentId _contracts = DocumentId.New();

    private static readonly DocumentId _recipes = DocumentId.New();

    private static CompiledArtifact Section(string key, string title, string summary, int level, string first, string last, params string[] chunks) => new()
    {
        Key = key,
        Title = title,
        Body = summary,
        SourceChunkIds = chunks,
        Fields = new Dictionary<string, string> { ["summary"] = summary, ["level"] = level.ToString(System.Globalization.CultureInfo.InvariantCulture), ["first_page"] = first, ["last_page"] = last },
    };

    private static CompiledArtifact Claim(string statement, string quote, string chunk) => new()
    {
        Key = "claim/" + statement.GetHashCode(StringComparison.Ordinal),
        Title = statement,
        Body = statement,
        SourceChunkIds = [chunk],
        Fields = new Dictionary<string, string> { [CompiledRecords.Field] = "claim", ["quote"] = quote, ["chunk_id"] = chunk },
    };

    private static async Task SeedAsync(CompilationHarness harness)
    {
        await harness.InAsync(async services =>
        {
            var store = services.GetRequiredService<ArtifactStore>();
            var context = services.GetRequiredService<CompilationDbContext>();
            await store.ReplaceAsync(harness.Workspace, harness.Dataset, _contracts, ArtifactKinds.PageIndex,
            [
                Section("section/", "Document", "Two supply contracts and their warranty terms.", 0, "1", "9", "c1", "c2", "c3", "c4"),
                Section("section/warranty", "Warranty", "The warranty lasts two years for parts.", 1, "2", "4", "c2", "c3"),
                Section("section/refunds", "Refunds", "Refunds are paid within thirty days.", 1, "5", "9", "c4"),
            ], [], 1, false, BacklogReasons.Changed, TestContext.Current.CancellationToken);
            await store.ReplaceAsync(harness.Workspace, harness.Dataset, _contracts, ArtifactKinds.Tree,
            [
                Claim("The warranty lasts two years.", "warranted for two years", "c2"),
                Claim("Refunds take thirty days.", "within thirty days", "c4"),
            ], [], 1, false, BacklogReasons.Changed, TestContext.Current.CancellationToken);
            await store.ReplaceAsync(harness.Workspace, harness.Dataset, _recipes, ArtifactKinds.PageIndex,
            [Section("section/", "Document", "Recipes for bread and cakes.", 0, "", "", "r1")], [], 1, false, BacklogReasons.Changed, TestContext.Current.CancellationToken);
            await store.ReplaceAsync(harness.Workspace, harness.Dataset, null, ArtifactKinds.Graph,
            [
                new CompiledArtifact { Key = "entity/a", Title = "Acme Corp", Body = "A supplier.", SourceChunkIds = ["c1"], Fields = new Dictionary<string, string> { ["aliases"] = "Acme Corp; ACME" } },
                new CompiledArtifact { Key = "entity/b", Title = "Globex", Body = "A buyer.", SourceChunkIds = ["c3", "c4"] },
                new CompiledArtifact { Key = "entity/c", Title = "Initech", Body = "A rival.", SourceChunkIds = ["r1"] },
            ], [], 0, false, BacklogReasons.Changed, TestContext.Current.CancellationToken);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            await store.ReplaceEdgesAsync(harness.Workspace, harness.Dataset, ArtifactKinds.Graph, null,
            [
                new CompiledEdge { From = "entity/a", To = "entity/b", Relation = "supplies", Weight = 3 },
                new CompiledEdge { From = "entity/c", To = "entity/a", Relation = "competes_with", Weight = 1 },
            ], TestContext.Current.CancellationToken);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
    }

    private static Task<T> NavigateAsync<T>(CompilationHarness harness, Func<INavigationService, Task<T>> read) =>
        harness.InAsync(services => read(services.GetRequiredService<INavigationService>()));

    [Fact]
    public async Task Tree_routing__returns_the_matching_documents_with_their_outlines()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var (otherWorkspace, otherDataset) = harness.OtherDataset();
        var empty = await NavigateAsync(harness, service => service.HasArtifactsAsync([harness.Dataset], TestContext.Current.CancellationToken));
        await SeedAsync(harness);

        var has = await NavigateAsync(harness, service => service.HasArtifactsAsync([harness.Dataset], TestContext.Current.CancellationToken));
        var routed = await NavigateAsync(harness, service => service.RouteAsync([harness.Dataset], "How long is the warranty?", 5, TestContext.Current.CancellationToken));
        var nothing = await NavigateAsync(harness, service => service.RouteAsync([harness.Dataset], "?!", 5, TestContext.Current.CancellationToken));
        var foreign = await NavigateAsync(harness, service => service.RouteAsync([otherDataset], "warranty", 5, TestContext.Current.CancellationToken));

        (empty, has).Should().Be((false, true));
        var found = routed.Should().ContainSingle("the recipes say nothing of a warranty").Subject;
        found.Document.Should().Be(_contracts);
        found.Outline.Should().BeEquivalentTo("Warranty", "Refunds");
        found.Score.Should().BeGreaterThan(0);
        nothing.Should().BeEmpty();
        foreign.Should().BeEmpty("a dataset of another workspace is not read");
        _ = otherWorkspace;
    }

    [Fact]
    public async Task Structure_drill_down__returns_the_outline_and_the_matching_claim_lines_with_their_chunks()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        await SeedAsync(harness);

        var structure = await NavigateAsync(harness, service => service.StructureAsync([harness.Dataset], _contracts, "warranty", TestContext.Current.CancellationToken));
        var all = await NavigateAsync(harness, service => service.StructureAsync([harness.Dataset], _contracts, null, TestContext.Current.CancellationToken));
        var none = await NavigateAsync(harness, service => service.StructureAsync([harness.Dataset], DocumentId.New(), null, TestContext.Current.CancellationToken));

        structure!.Outline.Select(section => (section.Title, section.Level, section.Pages)).Should().Equal(("Document", 0, "1-9"), ("Warranty", 1, "2-4"), ("Refunds", 1, "5-9"));
        structure.Claims.Should().ContainSingle().Which.Should().Be(new ClaimLine("The warranty lasts two years.", "warranted for two years", "c2"));
        all!.Claims.Should().HaveCount(2);
        none.Should().BeNull();
    }

    [Fact]
    public async Task The_section_of_a_chunk__is_the_smallest_that_holds_it()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        await SeedAsync(harness);

        var section = await NavigateAsync(harness, service => service.SectionOfAsync(harness.Dataset, _contracts, "c3", TestContext.Current.CancellationToken));
        var root = await NavigateAsync(harness, service => service.SectionOfAsync(harness.Dataset, _contracts, "c1", TestContext.Current.CancellationToken));
        var missing = await NavigateAsync(harness, service => service.SectionOfAsync(harness.Dataset, _contracts, "zz", TestContext.Current.CancellationToken));

        section.Should().Equal("c2", "c3");
        root.Should().HaveCount(4);
        missing.Should().BeEmpty();
    }

    [Fact]
    public async Task The_graph__gives_the_neighbours_of_the_entities_a_question_names()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        await SeedAsync(harness);

        var neighbours = await NavigateAsync(harness, service => service.NeighboursAsync([harness.Dataset], "Who does ACME supply?", TestContext.Current.CancellationToken));
        var nobody = await NavigateAsync(harness, service => service.NeighboursAsync([harness.Dataset], "Who bakes bread?", TestContext.Current.CancellationToken));

        var acme = neighbours.Should().ContainSingle().Subject;
        acme.Entity.Should().Be("Acme Corp");
        acme.NeighbourChunkIds.Should().Equal("c3", "c4", "r1");
        nobody.Should().BeEmpty();
        NavigationService.Words("Ab, the ACME-corp!").Should().BeEquivalentTo("THE", "ACME", "CORP");
    }
}
