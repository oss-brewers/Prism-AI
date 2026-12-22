using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Compilation.Application;
using PrismRag.Compilation.Contracts;
using PrismRag.Compilation.Domain;
using PrismRag.Compilation.Infrastructure;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Compilation.Tests;

[Trait("Category", "Component")]
public sealed class ArtifactEndpointsTests(CompilationApiHost host) : IClassFixture<CompilationApiHost>
{
    private async Task<(Client.PrismRagClient Owner, string Dataset, DocumentId Document)> DatasetAsync()
    {
        var owner = await host.OwnerAsync();
        var (created, dataset) = await CompilationApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = "Artifacts " + IdFactory.System.NewGuid().ToString("N"), embeddingModel = CompilationApiHost.EmbeddingModel });
        created.Should().Be(HttpStatusCode.Created, dataset.ToString());
        var id = DatasetId.Parse(dataset.GetProperty("id").GetString()!);
        var document = DocumentId.New();
        await StoreAsync(id, async (store, context, workspace) =>
        {
            await store.ReplaceAsync(workspace, id, document, ArtifactKinds.PageIndex,
            [
                new CompiledArtifact { Key = "section/", Title = "Document", Body = "The whole contract.", SourceChunkIds = ["c1", "c2"], Fields = new Dictionary<string, string> { ["level"] = "0", ["first_page"] = "1", ["last_page"] = "4" } },
                new CompiledArtifact { Key = "section/w", Title = "Warranty", Body = "Two years.", SourceChunkIds = ["c2"], Fields = new Dictionary<string, string> { ["level"] = "1", ["first_page"] = "3", ["last_page"] = "4" } },
            ], [], 1, false, BacklogReasons.Changed, TestContext.Current.CancellationToken);
            await store.ReplaceAsync(workspace, id, document, ArtifactKinds.Tree,
                [new CompiledArtifact { Key = "claim/1", Title = "Two years", Body = "The warranty lasts two years.", SourceChunkIds = ["c2"], Fields = new Dictionary<string, string> { [CompiledRecords.Field] = "claim", ["quote"] = "two years", ["chunk_id"] = "c2" } }],
                [], 1, false, BacklogReasons.Changed, TestContext.Current.CancellationToken);
            await store.ReplaceAsync(workspace, id, null, ArtifactKinds.Wiki,
                [new CompiledArtifact { Key = "wiki/warranty", Title = "Warranty", Body = "The warranty lasts two years [1].", SourceChunkIds = ["c2"] }],
                [], 0, false, BacklogReasons.Changed, TestContext.Current.CancellationToken);
            await store.ReplaceAsync(workspace, id, null, ArtifactKinds.Graph,
            [
                new CompiledArtifact { Key = "entity/a", Title = "Acme", Body = "A supplier.", SourceChunkIds = ["c1"], Fields = new Dictionary<string, string> { ["type"] = "organisation" } },
                new CompiledArtifact { Key = "entity/b", Title = "Globex", Body = "A buyer.", SourceChunkIds = ["c2"], Fields = new Dictionary<string, string> { ["type"] = "organisation" } },
            ], [], 0, false, BacklogReasons.Changed, TestContext.Current.CancellationToken);
            await store.ReplaceAsync(workspace, id, null, ArtifactKinds.Skills,
            [
                new CompiledArtifact { Key = "skills/root", Title = "Contracts", Body = "The supply contracts.", SourceChunkIds = ["c1"], Fields = new Dictionary<string, string> { ["children"] = "skills/doc/" + document } },
                new CompiledArtifact { Key = "skills/doc/" + document, Title = "Supply contract", Body = "A contract.", SourceChunkIds = ["c1"], Fields = new Dictionary<string, string> { ["children"] = string.Empty, ["document_id"] = document.ToString(), ["parent"] = "skills/root" } },
            ], [], 0, false, BacklogReasons.Changed, TestContext.Current.CancellationToken);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
            await store.ReplaceEdgesAsync(workspace, id, ArtifactKinds.Graph, null, [new CompiledEdge { From = "entity/a", To = "entity/b", Relation = "supplies", Weight = 2 }], TestContext.Current.CancellationToken);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        return (owner, id.ToString(), document);
    }

    private async Task StoreAsync(DatasetId dataset, Func<ArtifactStore, CompilationDbContext, WorkspaceId, Task> work)
    {
        var workspace = WorkspaceId.Parse(host.Team);
        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = host.Host.App.Services.CreateAsyncScope();
            await work(scope.ServiceProvider.GetRequiredService<ArtifactStore>(), scope.ServiceProvider.GetRequiredService<CompilationDbContext>(), workspace);
        }

        _ = dataset;
    }

    [Fact]
    public async Task Artifacts__are_listed_and_read_per_kind__with_the_graph__the_navigation_and_a_document_s_outline_and_claims()
    {
        var (owner, dataset, document) = await DatasetAsync();
        using var _ = owner;

        var (listed, all) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/artifacts?limit=3");
        var (_, next) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/artifacts?limit=3&cursor={all.GetProperty("nextCursor").GetString()}");
        var (_, pageIndex) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/artifacts?kind=page_index&document={document}");
        var (badKind, _) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/artifacts?kind=poem");
        var (badDocument, _) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/artifacts?document=nope");
        var wiki = pageIndex.ValueKind == JsonValueKind.Undefined ? default : (await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/artifacts?kind=wiki")).Body.GetProperty("items")[0];
        var (read, detail) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/artifacts/{wiki.GetProperty("id").GetString()}");
        var (_, graph) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/artifacts/graph");
        var (_, navigation) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/navigation");
        var (_, children) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/navigation/{navigation[0].GetProperty("id").GetString()}/children");
        var (missingNode, _) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/navigation/{IdFactory.System.NewGuid()}/children");
        var (_, skills) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/skills");
        var (_, structure) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{document}/structure");
        var (noStructure, _) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{DocumentId.New()}/structure");
        var (_, claims) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{document}/claims?query=warranty");

        listed.Should().Be(HttpStatusCode.OK, all.ToString());
        all.GetProperty("items").GetArrayLength().Should().Be(3);
        next.GetProperty("items").GetArrayLength().Should().Be(3, "eight artifacts make three pages of three");
        next.GetProperty("nextCursor").GetString().Should().NotBeNullOrEmpty();
        pageIndex.GetProperty("items").EnumerateArray().Select(item => item.GetProperty("key").GetString()).Should().Equal("section/", "section/w");
        (badKind, badDocument).Should().Be((HttpStatusCode.BadRequest, HttpStatusCode.BadRequest));
        read.Should().Be(HttpStatusCode.OK);
        detail.GetProperty("body").GetString().Should().Be("The warranty lasts two years [1].");
        detail.GetProperty("sources").EnumerateArray().Select(source => source.GetString()).Should().Equal("c2");
        graph.GetProperty("nodes").GetArrayLength().Should().Be(2);
        graph.GetProperty("edges")[0].GetProperty("relation").GetString().Should().Be("supplies");
        navigation.EnumerateArray().Select(node => node.GetProperty("title").GetString()).Should().Equal("Contracts", "Supply contract");
        children.EnumerateArray().Should().ContainSingle().Which.GetProperty("document").GetString().Should().Be(document.ToString());
        missingNode.Should().Be(HttpStatusCode.NotFound);
        skills.GetArrayLength().Should().Be(2);
        structure.GetProperty("sections").EnumerateArray().Select(section => (section.GetProperty("title").GetString(), section.GetProperty("pages").GetString())).Should().Equal(("Document", "1-4"), ("Warranty", "3-4"));
        noStructure.Should().Be(HttpStatusCode.NotFound);
        claims.EnumerateArray().Should().ContainSingle().Which.GetProperty("quote").GetString().Should().Be("two years");
    }

    [Fact]
    public async Task A_manual_edit__is_flagged_and_kept__a_regeneration_replaces_it__and_an_artifact_is_deleted()
    {
        var (owner, dataset, _) = await DatasetAsync();
        using var _ = owner;
        var wiki = (await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/artifacts?kind=wiki")).Body.GetProperty("items")[0].GetProperty("id").GetString()!;

        var (edited, page) = await CompilationApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/datasets/{dataset}/artifacts/{wiki}", new { body = "Edited by hand." });
        var (tooLong, _) = await CompilationApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/datasets/{dataset}/artifacts/{wiki}", new { title = "  " });
        await StoreAsync(DatasetId.Parse(dataset), async (store, context, workspace) =>
        {
            await store.ReplaceAsync(workspace, DatasetId.Parse(dataset), null, ArtifactKinds.Wiki, [new CompiledArtifact { Key = "wiki/warranty", Title = "Warranty", Body = "Compiled again.", SourceChunkIds = ["c2"] }], [], 0, false, BacklogReasons.Changed, TestContext.Current.CancellationToken);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        var (_, kept) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/artifacts/{wiki}");
        await StoreAsync(DatasetId.Parse(dataset), async (store, context, workspace) =>
        {
            await store.ReplaceAsync(workspace, DatasetId.Parse(dataset), null, ArtifactKinds.Wiki, [new CompiledArtifact { Key = "wiki/warranty", Title = "Warranty", Body = "Regenerated.", SourceChunkIds = ["c2"] }], [], 0, true, BacklogReasons.Manual, TestContext.Current.CancellationToken);
            await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        });
        var (_, regenerated) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/artifacts/{wiki}");
        var entity = (await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/artifacts?kind=graph")).Body.GetProperty("items")[0].GetProperty("id").GetString();
        var (deleted, _) = await CompilationApiHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/datasets/{dataset}/artifacts/{entity}");
        var (gone, _) = await CompilationApiHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/datasets/{dataset}/artifacts/{entity}");
        var (_, graph) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/artifacts/graph");

        edited.Should().Be(HttpStatusCode.OK, page.ToString());
        page.GetProperty("artifact").GetProperty("manual").GetBoolean().Should().BeTrue();
        page.GetProperty("artifact").GetProperty("updatedReason").GetString().Should().Be("edited");
        tooLong.Should().Be(HttpStatusCode.BadRequest);
        kept.GetProperty("body").GetString().Should().Be("Edited by hand.", "a compilation keeps a person's edit");
        regenerated.GetProperty("body").GetString().Should().Be("Regenerated.");
        regenerated.GetProperty("artifact").GetProperty("manual").GetBoolean().Should().BeFalse();
        (deleted, gone).Should().Be((HttpStatusCode.NoContent, HttpStatusCode.NotFound));
        graph.GetProperty("nodes").GetArrayLength().Should().Be(1);
        graph.GetProperty("edges").GetArrayLength().Should().Be(0, "the deleted entity's relations go with it");
    }

    [Fact]
    public async Task Another_workspace_s_dataset__answers_404()
    {
        var (owner, _, document) = await DatasetAsync();
        using var _ = owner;
        var foreign = DatasetId.New();

        foreach (var path in new[] { "artifacts", "artifacts/graph", "navigation", "skills", $"documents/{document}/structure", $"artifacts/{IdFactory.System.NewGuid()}" })
        {
            (await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{foreign}/{path}")).Status.Should().Be(HttpStatusCode.NotFound, path);
        }
    }
}
