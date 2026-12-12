using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Domain;
using PrismRag.SharedKernel.Ids;
using static PrismRag.Knowledge.Tests.KnowledgeHost;

namespace PrismRag.Knowledge.Tests;

/// <summary>
/// The generations of a document as ingestion moves them (design document 02, section 5.3): begun, activated with the
/// document's and the dataset's counts in one save, completed with the stage results only the old ones used, or
/// abandoned; the transition set that hides the other generation of a document in transition; and the chunks of the
/// active generation read through the search index.
/// </summary>
[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class GenerationTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private WorkspaceId Workspace => WorkspaceId.Parse(fixture.Team);

    private async Task<(DatasetId Dataset, DocumentId Document)> DocumentAsync(string stem)
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, stem);
        using var response = await UploadAsync(owner, dataset, [($"{stem}.txt", Uploads.Text($"{stem} {IdFactory.System.NewGuid():N}"))]);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var document = (await Uploads.JsonAsync(response)).EnumerateArray().Single().GetProperty("id").GetString()!;
        return (DatasetId.Parse(dataset), DocumentId.Parse(document));
    }

    private async Task<T> InWorkspaceAsync<T>(Func<IServiceProvider, Task<T>> work)
    {
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(Workspace);
        return await work(scope.ServiceProvider);
    }

    private Task<T> LifecycleAsync<T>(Func<IDocumentLifecycle, Task<T>> work) => InWorkspaceAsync(services => work(services.GetRequiredService<IDocumentLifecycle>()));

    [Fact]
    public async Task Activating__switches_the_document_to_the_generation__retires_the_one_before__and_moves_the_counts_of_the_dataset()
    {
        var (dataset, document) = await DocumentAsync("Activate");

        await LifecycleAsync(documents => documents.BeginGenerationAsync(document, 1, "hash-1", Cancellation));
        (await LifecycleAsync(documents => documents.ActivateGenerationAsync(document, 1, new DocumentStats(2, 10, 300), ["ws/a/parsed", "ws/a/chunks"], Cancellation))).Should().BeTrue();
        (await LifecycleAsync(documents => documents.CompleteGenerationAsync(document, Cancellation))).Should().BeEmpty();
        await LifecycleAsync(documents => documents.BeginGenerationAsync(document, 2, "hash-2", Cancellation));
        var inTransition = await Uploads.InWorkspaceAsync(fixture, context => context.Documents.AsNoTracking().SingleAsync(row => row.Id == document, Cancellation));
        (await LifecycleAsync(documents => documents.ActivateGenerationAsync(document, 2, new DocumentStats(2, 4, 100), ["ws/a/parsed", "ws/b/chunks"], Cancellation))).Should().BeTrue();
        (await LifecycleAsync(documents => documents.ActivateGenerationAsync(document, 2, new DocumentStats(2, 4, 100), ["ws/a/parsed", "ws/b/chunks"], Cancellation))).Should().BeTrue("activating the active generation again changes nothing");
        var switching = await Uploads.InWorkspaceAsync(fixture, context => context.Documents.AsNoTracking().SingleAsync(row => row.Id == document, Cancellation));
        var released = await LifecycleAsync(documents => documents.CompleteGenerationAsync(document, Cancellation));
        var (row, generations, stats) = await Uploads.InWorkspaceAsync(fixture, async context => (
            await context.Documents.AsNoTracking().SingleAsync(found => found.Id == document, Cancellation),
            await context.DocumentGenerations.AsNoTracking().Where(found => found.DocumentId == document).OrderBy(found => found.Generation).ToListAsync(Cancellation),
            (await context.Datasets.AsNoTracking().SingleAsync(found => found.Id == dataset, Cancellation)).Stats));

        inTransition.IndexingGeneration.Should().Be(2);
        inTransition.ActiveGeneration.Should().Be(1);
        switching.ActiveGeneration.Should().Be(2);
        switching.IndexingGeneration.Should().Be(1, "the document stays in the transition set until the old records are gone");
        released.Should().Equal(["ws/a/chunks"], "the parsed document is still used by the active generation");
        row.IndexingGeneration.Should().BeNull();
        row.Stats.Should().Be(new DocumentStats(2, 4, 100));
        generations.Select(found => (found.Generation, found.State, found.ChunkCount)).Should().Equal((1, GenerationState.Removed, 10), (2, GenerationState.Active, 4));
        generations[1].StageResults.Should().Equal("ws/a/parsed", "ws/b/chunks");
        (stats.Chunks, stats.Tokens).Should().Be((4L, 100L), "the dataset counts the chunks of its documents' active generations");
    }

    [Fact]
    public async Task An_abandoned_generation__is_removed_and_can_be_built_again__and_activating_one_that_was_never_begun__fails()
    {
        var (_, document) = await DocumentAsync("Abandon");

        await LifecycleAsync(documents => documents.BeginGenerationAsync(document, 1, "hash-1", Cancellation));
        await LifecycleAsync(async documents => { await documents.AbandonGenerationAsync(document, 1, Cancellation); return 0; });
        var abandoned = await Uploads.InWorkspaceAsync(fixture, async context => (
            await context.Documents.AsNoTracking().SingleAsync(found => found.Id == document, Cancellation),
            await context.DocumentGenerations.AsNoTracking().SingleAsync(found => found.DocumentId == document, Cancellation)));
        (await LifecycleAsync(documents => documents.ActivateGenerationAsync(document, 1, DocumentStats.Empty, [], Cancellation))).Should().BeFalse("a removed generation cannot become active");
        await LifecycleAsync(documents => documents.BeginGenerationAsync(document, 1, "hash-retry", Cancellation));
        var activated = await LifecycleAsync(documents => documents.ActivateGenerationAsync(document, 1, new DocumentStats(1, 1, 5), [], Cancellation));
        await LifecycleAsync(async documents => { await documents.AbandonGenerationAsync(document, 1, Cancellation); return 0; });
        var kept = await Uploads.InWorkspaceAsync(fixture, context => context.DocumentGenerations.AsNoTracking().SingleAsync(found => found.DocumentId == document, Cancellation));

        abandoned.Item1.IndexingGeneration.Should().BeNull();
        abandoned.Item1.ActiveGeneration.Should().Be(0);
        abandoned.Item2.State.Should().Be(GenerationState.Removed);
        activated.Should().BeTrue("a retry builds the removed generation again");
        kept.State.Should().Be(GenerationState.Active, "abandoning the active generation changes nothing");
        kept.ConfigHash.Should().Be("hash-retry");
        (await LifecycleAsync(documents => documents.ActivateGenerationAsync(document, 9, DocumentStats.Empty, [], Cancellation))).Should().BeFalse();
        (await LifecycleAsync(documents => documents.ActivateGenerationAsync(DocumentId.New(), 1, DocumentStats.Empty, [], Cancellation))).Should().BeFalse();
        (await LifecycleAsync(documents => documents.CompleteGenerationAsync(DocumentId.New(), Cancellation))).Should().BeEmpty();
        await LifecycleAsync(async documents => { await documents.AbandonGenerationAsync(DocumentId.New(), 1, Cancellation); return 0; });
    }

    [Fact]
    public async Task The_rows_of_a_generation__replace_its_own__and_only_the_active_generations_are_kept()
    {
        var (dataset, document) = await DocumentAsync("Rows");
        static DatasetRow Row(int index, string name) => new(index, new Dictionary<string, JsonElement> { ["Name"] = JsonSerializer.SerializeToElement(name), ["Price"] = JsonSerializer.SerializeToElement(index * 1.5) });
        Task<List<DatasetRowRecord>> RowsAsync() => Uploads.InWorkspaceAsync(fixture, context => context.DatasetRows.AsNoTracking().Where(row => row.DocumentId == document).OrderBy(row => row.Generation).ThenBy(row => row.RowIndex).ToListAsync(Cancellation));

        await LifecycleAsync(documents => documents.BeginGenerationAsync(document, 1, "hash-1", Cancellation));
        (await LifecycleAsync(documents => documents.WriteRowsAsync(document, 1, [Row(0, "Lamp"), Row(1, "Desk")], Cancellation))).Should().BeTrue();
        await LifecycleAsync(documents => documents.WriteRowsAsync(document, 1, [Row(0, "Lamp"), Row(1, "Chair")], Cancellation));
        await LifecycleAsync(documents => documents.ActivateGenerationAsync(document, 1, new DocumentStats(1, 2, 4), [], Cancellation));
        await LifecycleAsync(documents => documents.CompleteGenerationAsync(document, Cancellation));
        var first = await RowsAsync();
        await LifecycleAsync(documents => documents.BeginGenerationAsync(document, 2, "hash-2", Cancellation));
        await LifecycleAsync(documents => documents.WriteRowsAsync(document, 2, [Row(0, "Stool")], Cancellation));
        var both = await RowsAsync();
        await LifecycleAsync(async documents => { await documents.AbandonGenerationAsync(document, 2, Cancellation); return 0; });
        var abandoned = await RowsAsync();
        await LifecycleAsync(documents => documents.BeginGenerationAsync(document, 3, "hash-3", Cancellation));
        await LifecycleAsync(documents => documents.WriteRowsAsync(document, 3, [Row(0, "Bench")], Cancellation));
        await LifecycleAsync(documents => documents.ActivateGenerationAsync(document, 3, new DocumentStats(1, 1, 2), [], Cancellation));
        await LifecycleAsync(documents => documents.CompleteGenerationAsync(document, Cancellation));
        var replaced = await RowsAsync();

        first.Select(row => (row.Generation, row.RowIndex, row.Fields["Name"].GetString())).Should().Equal((1, 0, "Lamp"), (1, 1, "Chair"));
        first.Should().OnlyContain(row => row.DatasetId == dataset && row.WorkspaceId == Workspace);
        first[1].Fields["Price"].GetDouble().Should().Be(1.5);
        both.Should().HaveCount(3, "the rows of a generation being built sit beside the active one's until the switch");
        abandoned.Select(row => row.Generation).Should().Equal(1, 1);
        replaced.Select(row => (row.Generation, row.Fields["Name"].GetString())).Should().Equal((3, "Bench"));
        (await LifecycleAsync(documents => documents.WriteRowsAsync(DocumentId.New(), 1, [], Cancellation))).Should().BeFalse();
    }

    [Fact]
    public async Task The_index_context__names_the_datasets_model_width_and_priority__and_a_missing_document__has_none()
    {
        var (dataset, document) = await DocumentAsync("Context");

        var context = await LifecycleAsync(documents => documents.IndexContextAsync(document, Cancellation));
        var missing = await LifecycleAsync(documents => documents.IndexContextAsync(DocumentId.New(), Cancellation));

        context.Should().BeEquivalentTo(new { Document = document, Workspace, Dataset = dataset, Name = "Context.txt", Enabled = true, Priority = 0, EmbeddingModel, EmbeddingDimensions = 64, ActiveGeneration = 0 });
        missing.Should().BeNull();
    }

    [Fact]
    public async Task A_run_s_end_on_a_document_never_queued__is_refused__and_the_document_left_as_it_was()
    {
        // D-R1-54: the states a run's end walks through start from queued; a document never queued has none to take.
        var (_, document) = await DocumentAsync("Unqueued");
        var before = await Uploads.InWorkspaceAsync(fixture, context => context.Documents.AsNoTracking().SingleAsync(row => row.Id == document, Cancellation));

        var ended = await LifecycleAsync(documents => documents.SetIngestionStatusAsync(document, DocumentIngestionStatus.Succeeded, Cancellation));
        var after = await Uploads.InWorkspaceAsync(fixture, context => context.Documents.AsNoTracking().SingleAsync(row => row.Id == document, Cancellation));

        before.Status.Should().Be(DocumentStatus.Pending);
        ended.Should().BeFalse();
        after.Status.Should().Be(DocumentStatus.Pending);
    }

    [Fact]
    public async Task A_document_or_dataset_that_does_not_exist__is_changed_by_no_step_of_ingestion()
    {
        var (dataset, document) = await DocumentAsync("Missing");
        var nobody = DocumentId.New();
        var stats = new DocumentStats(1, 1, 1);

        var status = await LifecycleAsync(documents => documents.SetIngestionStatusAsync(nobody, DocumentIngestionStatus.Running, Cancellation));
        var thumbnail = await LifecycleAsync(documents => documents.SetThumbnailAsync(nobody, "ws/x/thumb.png", Cancellation));
        var begun = await LifecycleAsync(documents => documents.BeginGenerationAsync(nobody, 1, "hash-1", Cancellation));
        var merged = await LifecycleAsync(documents => documents.MergeMetadataAsync(nobody, new Dictionary<string, JsonElement>(), Cancellation));
        var noDataset = await LifecycleAsync(documents => documents.SwitchEmbeddingModelAsync(DatasetId.New(), EmbeddingModel, 64, [new GenerationSwitch(document, 1, stats, [])], Cancellation));
        var neverBuilt = await LifecycleAsync(documents => documents.SwitchEmbeddingModelAsync(dataset, EmbeddingModel, 64, [new GenerationSwitch(document, 7, stats, [])], Cancellation));
        var otherDocument = await LifecycleAsync(documents => documents.SwitchEmbeddingModelAsync(dataset, EmbeddingModel, 64, [new GenerationSwitch(nobody, 1, stats, [])], Cancellation));
        var unchanged = await Uploads.InWorkspaceAsync(fixture, context => context.Documents.AsNoTracking().SingleAsync(row => row.Id == document, Cancellation));

        new[] { status, thumbnail, begun, noDataset, neverBuilt, otherDocument }.Should().AllBeEquivalentTo(false);
        merged.Should().BeNull();
        unchanged.ActiveGeneration.Should().Be(0, "a switch with a generation never built changes nothing");
    }

    [Fact]
    public async Task The_transition_set__holds_the_documents_being_indexed_with_their_active_generation__and_is_kept_for_a_while()
    {
        var (dataset, document) = await DocumentAsync("Transition");
        var (otherDataset, _) = await DocumentAsync("Quiet");
        var provider = fixture.Host.App.Services.GetRequiredService<ITransitionSetProvider>();

        var before = await InWorkspaceAsync(_ => provider.GetAsync([dataset, otherDataset], Cancellation));
        await LifecycleAsync(documents => documents.BeginGenerationAsync(document, 1, "hash", Cancellation));
        var cached = await InWorkspaceAsync(_ => provider.GetAsync([otherDataset, dataset, dataset], Cancellation));
        var fresh = await InWorkspaceAsync(_ => provider.GetAsync([dataset], Cancellation));

        before.Active.Should().BeEmpty();
        cached.Active.Should().BeEmpty("the set of the same datasets is kept for its lifetime");
        fresh.Active.Should().Equal(new Dictionary<DocumentId, int> { [document] = 0 });
        fresh.IsVisible(document, 1).Should().BeFalse("nothing of a document being indexed for the first time is shown");
        fresh.IsVisible(document, 0).Should().BeTrue();
        fresh.IsVisible(DocumentId.New(), 5).Should().BeTrue();
        fresh.IsVisible(null, 5).Should().BeTrue();
        (await provider.GetAsync([], Cancellation)).Should().BeSameAs(TransitionSet.Empty);
    }

    [Fact]
    public async Task The_chunk_store__reads_the_active_generation_in_reading_order__by_page__and_one_by_one()
    {
        var (dataset, document) = await DocumentAsync("Chunks");
        var search = fixture.Host.App.Services.GetRequiredService<ISearchIndexProvider>();
        await search.EnsureCollectionAsync(ChunkCollection.Spec(64), Cancellation);
        var index = search.GetIndex(CollectionName.Chunks(64));
        IndexRecord Record(string id, int generation, int ordinal) => new()
        {
            Id = id,
            Workspace = Workspace,
            Dataset = dataset,
            Document = document,
            Generation = generation,
            Fields = new Dictionary<string, object?>
            {
                [IndexFields.DocumentId] = document.ToString(),
                [IndexFields.Generation] = generation,
                [IndexFields.Ordinal] = ordinal,
                [IndexFields.Kind] = "text",
                [IndexFields.Text] = $"chunk {ordinal} of {generation}",
                [IndexFields.TokenCount] = 3,
                [IndexFields.Pages] = new[] { ordinal + 1 },
                [IndexFields.HeadingPath] = new[] { "Intro" },
                [IndexFields.Available] = ordinal != 1,
            },
            Vector = new float[64],
        };
        var none = await InWorkspaceAsync(services => services.GetRequiredService<IChunkStore>().ListAsync(dataset, document, null, null, 0, 10, Cancellation));
        await index.UpsertAsync([Record("g1-c2", 1, 2), Record("g1-c0", 1, 0), Record("g1-c1", 1, 1), Record("g2-c0", 2, 0)], Cancellation);
        await LifecycleAsync(documents => documents.BeginGenerationAsync(document, 1, "hash", Cancellation));
        await LifecycleAsync(documents => documents.ActivateGenerationAsync(document, 1, new DocumentStats(1, 3, 9), [], Cancellation));
        var (all, page, one, other) = await InWorkspaceAsync(async services =>
        {
            var chunks = services.GetRequiredService<IChunkStore>();
            return (
                await chunks.ListAsync(dataset, document, null, null, 0, 10, Cancellation),
                await chunks.ListAsync(dataset, document, null, null, 1, 1, Cancellation),
                await chunks.GetAsync(dataset, document, "g1-c1", Cancellation),
                await chunks.GetAsync(dataset, document, "g2-c0", Cancellation));
        });

        none.Should().BeEmpty("a document with no active generation has no chunks to show");
        all.Should().NotBeNull();
        all!.Select(chunk => chunk.Id).Should().Equal("g1-c0", "g1-c1", "g1-c2");
        all![0].Should().BeEquivalentTo(new { Ordinal = 0, Kind = "text", Text = "chunk 0 of 1", TokenCount = 3, Available = true });
        all![0].Pages.Should().Equal(1);
        all![0].HeadingPath.Should().Equal("Intro");
        page!.Select(chunk => chunk.Id).Should().Equal("g1-c1");
        one!.Available.Should().BeFalse();
        other.Should().BeNull("a record of another generation is not the document's chunk");
        (await InWorkspaceAsync(services => services.GetRequiredService<IChunkStore>().GetAsync(dataset, DocumentId.New(), "g1-c0", Cancellation))).Should().BeNull();
    }
}

/// <summary>The chunk list of a document through the API (FR-CHK-001): reading order, paging, search, the active generation only.</summary>
[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class ListChunksTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task The_chunks__come_in_reading_order__by_page__found_by_search__and_of_the_active_generation_only()
    {
        using var owner = await fixture.OwnerAsync();
        var datasetText = await Uploads.DatasetAsync(fixture, "Chunk list");
        using var uploaded = await UploadAsync(owner, datasetText, [("list.txt", Uploads.Text($"list {IdFactory.System.NewGuid():N}"))]);
        var documentText = (await Uploads.JsonAsync(uploaded)).EnumerateArray().Single().GetProperty("id").GetString()!;
        var workspace = WorkspaceId.Parse(fixture.Team);
        var dataset = DatasetId.Parse(datasetText);
        var document = DocumentId.Parse(documentText);
        var search = fixture.Host.App.Services.GetRequiredService<ISearchIndexProvider>();
        await search.EnsureCollectionAsync(ChunkCollection.Spec(64), Cancellation);
        IndexRecord Record(int generation, int ordinal, string text) => new()
        {
            Id = $"{documentText}-{generation}-{ordinal}",
            Workspace = workspace,
            Dataset = dataset,
            Document = document,
            Generation = generation,
            Fields = new Dictionary<string, object?> { [IndexFields.DocumentId] = documentText, [IndexFields.Generation] = generation, [IndexFields.Ordinal] = ordinal, [IndexFields.Text] = text, [IndexFields.Kind] = "text" },
            Vector = new float[64],
        };
        await search.GetIndex(CollectionName.Chunks(64)).UpsertAsync([Record(1, 2, "Gamma rays"), Record(1, 0, "Alpha waves"), Record(1, 1, "Beta blockers"), Record(2, 0, "Next generation")], Cancellation);
        await using (var scope = fixture.Host.App.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(workspace))
        {
            var documents = scope.ServiceProvider.GetRequiredService<IDocumentLifecycle>();
            await documents.BeginGenerationAsync(document, 1, "hash", Cancellation);
            await documents.ActivateGenerationAsync(document, 1, new DocumentStats(1, 3, 6), [], Cancellation);
        }

        var path = $"api/v1/datasets/{datasetText}/documents/{documentText}/chunks";
        var first = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{path}?limit=2");
        var second = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{path}?limit=2&cursor={first.GetProperty("nextCursor").GetString()}");
        var found = await SendAsync<JsonElement>(owner, HttpMethod.Get, $"{path}?search=BETA");
        using var missing = await SendRawAsync(owner, HttpMethod.Get, $"api/v1/datasets/{datasetText}/documents/{DocumentId.New()}/chunks");

        static IEnumerable<string?> Texts(JsonElement page) => page.GetProperty("items").EnumerateArray().Select(chunk => chunk.GetProperty("text").GetString());
        Texts(first).Should().Equal("Alpha waves", "Beta blockers");
        Texts(second).Should().Equal("Gamma rays");
        second.GetProperty("nextCursor").ValueKind.Should().Be(JsonValueKind.Null);
        Texts(found).Should().Equal("Beta blockers");
        missing.StatusCode.Should().Be(HttpStatusCode.NotFound);
    }
}
