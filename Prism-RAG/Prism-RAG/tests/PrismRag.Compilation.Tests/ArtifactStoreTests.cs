using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Compilation.Application;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Domain;
using PrismRag.Compilation.Infrastructure;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Tests;

[Trait("Category", "Component")]
public sealed class ArtifactStoreTests
{
    private static CompiledArtifact Page(string key, string body, params string[] sources) =>
        new() { Key = key, Title = key.ToUpperInvariant(), Body = body, SourceChunkIds = sources };

    private static Task<(int Written, int Unchanged)> ReplaceAsync(CompilationHarness harness, DocumentId? document, IReadOnlyList<CompiledArtifact> artifacts, bool regenerate = false, int generation = 1, params string[] deleted) =>
        harness.InAsync(async services =>
        {
            var result = await services.GetRequiredService<ArtifactStore>().ReplaceAsync(harness.Workspace, harness.Dataset, document, ArtifactKinds.Wiki, artifacts, deleted, generation, regenerate, BacklogReasons.Changed, TestContext.Current.CancellationToken);
            await services.GetRequiredService<CompilationDbContext>().SaveChangesAsync(TestContext.Current.CancellationToken);
            return result;
        });

    private static Task<List<Artifact>> ArtifactsAsync(CompilationHarness harness) =>
        harness.InAsync(services => services.GetRequiredService<CompilationDbContext>().Artifacts.AsNoTracking().OrderBy(artifact => artifact.Slug).ToListAsync(TestContext.Current.CancellationToken));

    [Fact]
    public async Task A_document_s_set__is_replaced_at_once_by_its_next_compilation()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var document = DocumentId.New();
        await ReplaceAsync(harness, document, [Page("a", "first", "c1"), Page("b", "second", "c2")]);

        var (written, unchanged) = await ReplaceAsync(harness, document, [Page("a", "first", "c1"), Page("c", "third", "c3"), Page("c", "third, rewritten", "c3")], generation: 2);

        written.Should().Be(1, "only c is new; a did not change");
        unchanged.Should().Be(1);
        var artifacts = await ArtifactsAsync(harness);
        artifacts.Select(artifact => artifact.Slug).Should().Equal("a", "c");
        artifacts.Should().OnlyContain(artifact => artifact.Generation == 2 && artifact.DocumentId == document);
        artifacts[1].Body.Should().Contain("third, rewritten", "the last write of a key wins");
        artifacts[1].Sources.Should().Be("""["c3"]""");
    }

    [Fact]
    public async Task A_manual_edit__is_kept_unless_a_regeneration_is_asked_for()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var document = DocumentId.New();
        await ReplaceAsync(harness, document, [Page("a", "compiled", "c1"), Page("b", "compiled", "c2")]);
        await harness.InAsync(async services =>
        {
            var context = services.GetRequiredService<CompilationDbContext>();
            await context.Artifacts.Where(artifact => artifact.Slug != "z").ExecuteUpdateAsync(set => set.SetProperty(artifact => artifact.IsManual, true).SetProperty(artifact => artifact.Body, "{\"body\":\"edited\"}"), TestContext.Current.CancellationToken);
        });

        var kept = await ReplaceAsync(harness, document, [Page("a", "compiled again", "c1")]);
        var afterKeep = await ArtifactsAsync(harness);
        var regenerated = await ReplaceAsync(harness, document, [Page("a", "compiled again", "c1")], regenerate: true);
        var afterRegenerate = await ArtifactsAsync(harness);

        kept.Should().Be((0, 1));
        afterKeep.Select(artifact => (artifact.Slug, artifact.IsManual)).Should().Equal(("a", true), ("b", true));
        afterKeep.Should().OnlyContain(artifact => artifact.Body.Contains("edited", StringComparison.Ordinal));
        regenerated.Written.Should().Be(1);
        afterRegenerate.Should().ContainSingle().Which.IsManual.Should().BeFalse();
        afterRegenerate[0].Body.Should().Contain("compiled again");
    }

    [Fact]
    public async Task A_dataset_set__loses_only_what_a_compilation_removes()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        await ReplaceAsync(harness, null, [Page("doc/1", "one", "c1"), Page("doc/2", "two", "c2"), Page("doc/3", "three", "c3")]);

        await ReplaceAsync(harness, null, [Page("doc/1", "one, updated", "c1")], deleted: "doc/2");

        (await ArtifactsAsync(harness)).Select(artifact => artifact.Slug).Should().Equal("doc/1", "doc/3");
    }

    [Fact]
    public async Task A_deleted_document__takes_its_artifacts_with_it_and_queues_its_removal_for_dataset_kinds()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var group = await harness.GroupAsync(null, ArtifactKinds.Wiki, ArtifactKinds.PageIndex);
        var gone = DocumentId.New();
        var kept = DocumentId.New();
        await ReplaceAsync(harness, gone, [Page("a", "of the gone one", "c1")]);
        await ReplaceAsync(harness, kept, [Page("b", "of the kept one", "c2")]);
        await harness.InAsync(async services =>
        {
            var context = services.GetRequiredService<CompilationDbContext>();
            foreach (var kind in new[] { ArtifactKinds.Wiki, ArtifactKinds.PageIndex })
            {
                context.Runs.Add(new CompileRun { Id = IdFactory.System.NewGuid(), WorkspaceId = harness.Workspace, DatasetId = harness.Dataset, Kind = kind, TemplateGroupId = group, Status = CompileRunStates.Succeeded, StartedAt = harness.Clock.GetUtcNow() });
            }

            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        await harness.InAsync(async services =>
        {
            var handler = services.GetRequiredService<DocumentsDeletedHandler>();
            var result = await handler.HandleAsync(new DocumentsDeleted(harness.Workspace, harness.Dataset, [gone]), new IntegrationEventContext("m1", harness.Clock.GetUtcNow(), harness.Workspace), TestContext.Current.CancellationToken);
            result.IsSuccess.Should().BeTrue();
            await services.GetRequiredService<CompilationDbContext>().SaveChangesAsync(TestContext.Current.CancellationToken);
        });

        (await ArtifactsAsync(harness)).Select(artifact => artifact.DocumentId).Should().Equal(kept);
        (await harness.CountAsync($"SELECT count(*) FROM compile_backlog WHERE document_id = '{gone.Value}' AND kind = 'wiki' AND reason = 'removed'")).Should().Be(1);
        (await harness.CountAsync("SELECT count(*) FROM compile_backlog WHERE kind = 'page_index'")).Should().Be(0, "a document-scope kind lost its artifacts with the document");
    }

    [Fact]
    public async Task A_kind_s_artifacts__are_read_back_as_written__and_its_edges_are_replaced()
    {
        await using var harness = await CompilationHarness.CreateAsync();
        var document = DocumentId.New();
        var tagged = Page("b", "second", "c2") with { Fields = new Dictionary<string, string> { ["type"] = "person" } };
        await ReplaceAsync(harness, null, [Page("a", "first", "c1"), tagged, Page("c", "third", "c3")]);
        await ReplaceAsync(harness, document, [Page("d", "of a document", "c4")]);

        var all = await harness.InAsync(services => services.GetRequiredService<ArtifactStore>().ReadAsync(harness.Dataset, ArtifactKinds.Wiki, null, TestContext.Current.CancellationToken));
        var ofDocument = await harness.InAsync(services => services.GetRequiredService<ArtifactStore>().ReadAsync(harness.Dataset, ArtifactKinds.Wiki, document, TestContext.Current.CancellationToken));
        Task<int> EdgesAsync(params CompiledEdge[] edges) => harness.InAsync(async services =>
        {
            var added = await services.GetRequiredService<ArtifactStore>().ReplaceEdgesAsync(harness.Workspace, harness.Dataset, ArtifactKinds.Wiki, null, edges, TestContext.Current.CancellationToken);
            await services.GetRequiredService<CompilationDbContext>().SaveChangesAsync(TestContext.Current.CancellationToken);
            return added;
        });
        var first = await EdgesAsync(new CompiledEdge { From = "a", To = "b", Relation = "knows", Weight = 2, SourceChunkIds = ["c1"] }, new CompiledEdge { From = "a", To = "missing", Relation = "knows" });
        var second = await EdgesAsync(new CompiledEdge { From = "b", To = "c", Relation = "follows" });

        all.Select(artifact => artifact.Key).Should().Equal(["a", "b", "c"], "the dataset's own artifacts are read apart from a document's");
        all[1].Should().BeEquivalentTo(tagged);
        ofDocument.Select(artifact => artifact.Key).Should().Equal("d");
        (first, second).Should().Be((1, 1), "an edge to an artifact that is not one is left out");
        (await harness.CountAsync("SELECT count(*) FROM artifact_edges")).Should().Be(1, "the kind's edges were replaced");
        (await harness.CountAsync("SELECT count(*) FROM artifact_edges WHERE relation = 'follows'")).Should().Be(1);
    }

    [Fact]
    public void The_content_hash__covers_title_body_sources_and_fields()
    {
        var page = Page("a", "body", "c1");

        var hashes = new[]
        {
            ArtifactStore.HashOf(page),
            ArtifactStore.HashOf(page with { Title = "Other" }),
            ArtifactStore.HashOf(page with { Body = "other" }),
            ArtifactStore.HashOf(page with { SourceChunkIds = ["c2"] }),
            ArtifactStore.HashOf(page with { Fields = new Dictionary<string, string> { ["x"] = "y" } }),
        };

        hashes.Should().OnlyHaveUniqueItems();
        ArtifactStore.HashOf(page with { }).Should().Be(hashes[0]);
    }
}
