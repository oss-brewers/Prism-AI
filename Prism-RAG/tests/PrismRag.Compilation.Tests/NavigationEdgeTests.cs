using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Compilation.Application;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Domain;
using PrismRag.Compilation.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Tests;

/// <summary>The edges of the reads of compiled artifacts: structures without sections, sections without pages, claims without chunks, and artifacts edited or read at their limits.</summary>
[Trait("Category", "Component")]
public sealed class NavigationEdgeTests
{
    private static readonly DocumentId _manual = DocumentId.New();

    private static readonly DocumentId _leaflet = DocumentId.New();

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static async Task SeedAsync(CompilationHarness harness)
    {
        await harness.InAsync(async services =>
        {
            var store = services.GetRequiredService<ArtifactStore>();
            var context = services.GetRequiredService<CompilationDbContext>();

            // A document whose structure is a tree alone: a node without a summary, and claims without a chunk of their own.
            await store.ReplaceAsync(harness.Workspace, harness.Dataset, _manual, ArtifactKinds.Tree,
            [
                new CompiledArtifact { Key = "tree/1/leave", Title = "Leave policy", Body = "Annual leave is twenty five days.", SourceChunkIds = ["m1"] },
                new CompiledArtifact { Key = "claim/1", Title = "Leave", Body = "Annual leave is twenty five days.", SourceChunkIds = ["m1"], Fields = new Dictionary<string, string> { [CompiledRecords.Field] = "claim", ["quote"] = "twenty five days" } },
                new CompiledArtifact { Key = "claim/2", Title = "Carry over", Body = "Annual leave may be carried over.", SourceChunkIds = [], Fields = new Dictionary<string, string> { [CompiledRecords.Field] = "claim" } },
            ], [], 1, false, BacklogReasons.Changed, Cancellation);

            // A document whose sections have a single page, no pages, no level and no chunks.
            await store.ReplaceAsync(harness.Workspace, harness.Dataset, _leaflet, ArtifactKinds.PageIndex,
            [
                new CompiledArtifact { Key = "section/", Title = "Leaflet", Body = "A leaflet.", SourceChunkIds = ["l1"], Fields = new Dictionary<string, string> { ["level"] = "top", ["first_page"] = "3", ["last_page"] = "3" } },
                new CompiledArtifact { Key = "section/empty", Title = "Notes", Body = "Nothing.", SourceChunkIds = [], Fields = new Dictionary<string, string> { ["level"] = "1" } },
            ], [], 1, false, BacklogReasons.Changed, Cancellation);

            // An entity without a type, one whose names have no word long enough to be matched, and a skills directory.
            await store.ReplaceAsync(harness.Workspace, harness.Dataset, null, ArtifactKinds.Graph,
            [
                new CompiledArtifact { Key = "entity/hr", Title = "HR", Body = "The people team.", SourceChunkIds = ["m1"], Fields = new Dictionary<string, string> { ["aliases"] = "HR; H.R." } },
                new CompiledArtifact { Key = "entity/policy", Title = "Leave policy", Body = "The policy.", SourceChunkIds = ["m1"] },
            ], [], 0, false, BacklogReasons.Changed, Cancellation);
            await store.ReplaceAsync(harness.Workspace, harness.Dataset, null, ArtifactKinds.Skills,
            [
                new CompiledArtifact { Key = "skills/root", Title = "Handbook", Body = "The handbook.", SourceChunkIds = ["m1"], Fields = new Dictionary<string, string> { ["children"] = "skills/doc,skills/missing" } },
                new CompiledArtifact { Key = "skills/doc", Title = "Manual", Body = "The manual.", SourceChunkIds = ["m1"], Fields = new Dictionary<string, string> { ["document_id"] = _manual.ToString() } },
            ], [], 0, false, BacklogReasons.Changed, Cancellation);
            await context.SaveChangesAsync(Cancellation);
        });
    }

    private static Task<T> NavigateAsync<T>(CompilationHarness harness, Func<INavigationService, Task<T>> read) =>
        harness.InAsync(services => read(services.GetRequiredService<INavigationService>()));

    private static Task<T> ArtifactsAsync<T>(CompilationHarness harness, Func<Artifacts, Task<T>> read) =>
        harness.InAsync(services => read(services.GetRequiredService<Artifacts>()));

    [Fact]
    public async Task A_structure_of_a_tree_alone__is_routed_by_its_nodes__and_its_claims_cite_what_they_have()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        await SeedAsync(harness);

        var routed = await NavigateAsync(harness, service => service.RouteAsync([harness.Dataset], "annual leave", 5, Cancellation));
        var structure = await NavigateAsync(harness, service => service.StructureAsync([harness.Dataset], _manual, "leave", Cancellation));
        var unmatched = await NavigateAsync(harness, service => service.StructureAsync([harness.Dataset], _manual, "pensions", Cancellation));

        routed.Should().ContainSingle().Which.Outline.Should().Equal("Leave policy");
        structure!.Outline.Should().BeEmpty("the document has no page index");
        structure.Claims.Select(claim => claim.ChunkId).Should().BeEquivalentTo("m1", string.Empty);
        unmatched!.Claims.Should().BeEmpty();
    }

    [Fact]
    public async Task Sections__show_a_single_page_as_one__no_pages_as_none__an_unreadable_level_as_the_top__and_a_section_without_chunks_last()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        await SeedAsync(harness);
        var (_, foreign) = harness.OtherDataset();

        var structure = await NavigateAsync(harness, service => service.StructureAsync([harness.Dataset], _leaflet, null, Cancellation));
        var unreadable = await NavigateAsync(harness, service => service.SectionOfAsync(foreign, _leaflet, "l1", Cancellation));
        var silent = await NavigateAsync(harness, service => service.NeighboursAsync([harness.Dataset], "?!", Cancellation));
        var elsewhere = await NavigateAsync(harness, service => service.NeighboursAsync([foreign], "leave policy", Cancellation));
        var unnamed = await NavigateAsync(harness, service => service.NeighboursAsync([harness.Dataset], "Ask HR", Cancellation));
        var named = await NavigateAsync(harness, service => service.NeighboursAsync([harness.Dataset], "What does the leave policy say?", Cancellation));

        structure!.Outline.Select(section => (section.Title, section.Level, section.Pages)).Should().Equal(("Leaflet", 0, "3"), ("Notes", 1, (string?)null));
        unreadable.Should().BeEmpty();
        silent.Should().BeEmpty();
        elsewhere.Should().BeEmpty();
        unnamed.Should().BeEmpty("a name of two letters is no word to match");
        named.Should().ContainSingle().Which.NeighbourChunkIds.Should().BeEmpty("the entity has no relations");
    }

    [Fact]
    public async Task Artifacts__are_edited_one_field_at_a_time__refused_out_of_range__and_read_with_their_defaults()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        await SeedAsync(harness);
        var graph = await ArtifactsAsync(harness, artifacts => artifacts.GraphAsync(harness.Dataset, Cancellation));
        var policy = graph.Value.Nodes.Single(node => node.Name == "Leave policy");

        var blank = await ArtifactsAsync(harness, artifacts => artifacts.UpdateAsync(harness.Dataset, policy.Id, new UpdateArtifactRequest(Title: " "), Cancellation));
        var huge = await ArtifactsAsync(harness, artifacts => artifacts.UpdateAsync(harness.Dataset, policy.Id, new UpdateArtifactRequest(Body: new string('x', Artifacts.MaximumBody + 1)), Cancellation));
        var titled = await ArtifactsAsync(harness, artifacts => artifacts.UpdateAsync(harness.Dataset, policy.Id, new UpdateArtifactRequest(Title: "Leave rules"), Cancellation));
        var bodied = await ArtifactsAsync(harness, artifacts => artifacts.UpdateAsync(harness.Dataset, policy.Id, new UpdateArtifactRequest(Body: "The rules of leave."), Cancellation));
        var missing = await ArtifactsAsync(harness, artifacts => artifacts.UpdateAsync(harness.Dataset, Guid.Empty, new UpdateArtifactRequest(Title: "x"), Cancellation));

        policy.Type.Should().BeEmpty("an entity without a type has none");
        blank.Error.Should().BeOfType<ValidationError>();
        huge.Error.Should().BeOfType<ValidationError>();
        (titled.Value.Artifact.Title, titled.Value.Body).Should().Be(("Leave rules", "The policy."));
        (bodied.Value.Artifact.Title, bodied.Value.Body).Should().Be(("Leave rules", "The rules of leave."));
        missing.Error.Kind.Should().Be(ErrorKind.NotFound);
    }

    [Fact]
    public async Task The_skills_directory__lists_the_children_it_has__and_a_node_it_does_not_have_is_not_found()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var empty = await ArtifactsAsync(harness, artifacts => artifacts.NavigationAsync(harness.Dataset, null, Cancellation));
        await SeedAsync(harness);

        var root = await ArtifactsAsync(harness, artifacts => artifacts.NavigationAsync(harness.Dataset, null, Cancellation));
        var children = await ArtifactsAsync(harness, artifacts => artifacts.NavigationAsync(harness.Dataset, root.Value[0].Id, Cancellation));
        var leaf = await ArtifactsAsync(harness, artifacts => artifacts.NavigationAsync(harness.Dataset, children.Value[0].Id, Cancellation));
        var unknown = await ArtifactsAsync(harness, artifacts => artifacts.NavigationAsync(harness.Dataset, Guid.Empty, Cancellation));
        var skills = await ArtifactsAsync(harness, artifacts => artifacts.SkillsAsync(harness.Dataset, Cancellation));

        empty.Value.Should().BeEmpty();
        root.Value.Select(node => (node.Title, node.Children)).Should().Equal(("Handbook", 2), ("Manual", 0));
        children.Value.Should().ContainSingle().Which.Document.Should().Be(_manual, "a child the directory names but does not hold is left out");
        leaf.Value.Should().BeEmpty();
        unknown.Error.Kind.Should().Be(ErrorKind.NotFound);
        skills.Value.Single(node => node.Title == "Manual").Document.Should().Be(_manual);
    }
}
