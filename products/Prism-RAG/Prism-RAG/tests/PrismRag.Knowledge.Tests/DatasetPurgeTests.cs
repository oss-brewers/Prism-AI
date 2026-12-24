using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel.Ids;
using static PrismRag.Knowledge.Tests.KnowledgeHost;

namespace PrismRag.Knowledge.Tests;

/// <summary>The purge of a deleted dataset, run as the worker runs it, against PostgreSQL and the in-memory search index.</summary>
[Trait("Category", "Integration")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class DatasetPurgeTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static IndexRecord Chunk(string id, WorkspaceId workspace, DatasetId dataset) => new()
    {
        Id = id,
        Workspace = workspace,
        Dataset = dataset,
        Generation = 1,
        Fields = new Dictionary<string, object?> { [IndexFields.Text] = "A chunk." },
    };

    private async Task<JobOutcome> PurgeAsync(WorkspaceId workspace, DatasetId dataset)
    {
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(workspace);
        var envelope = DatasetPurgeJob.Envelope(workspace, dataset, IdFactory.System);
        return await scope.ServiceProvider.GetRequiredService<DatasetPurgeJobHandler>().HandleAsync(DatasetPurgeJob.FromEnvelope(envelope), new JobContext(envelope, 1, 5), Cancellation);
    }

    private async Task<bool> RowExistsAsync(WorkspaceId workspace, DatasetId dataset)
    {
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(workspace);
        return await scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>().Datasets.AnyAsync(row => row.Id == dataset, Cancellation);
    }

    [Fact]
    public async Task A_deleted_dataset__loses_its_index_records_and_its_row__and_a_second_purge_does_nothing()
    {
        using var owner = await fixture.OwnerAsync();
        var (doomed, _) = await CreateAsync(owner, new { name = UniqueName("Doomed") });
        var (kept, _) = await CreateAsync(owner, new { name = UniqueName("Kept") });
        var workspace = WorkspaceId.Parse(fixture.Team);
        var doomedId = DatasetId.Parse(doomed.GetProperty("id").GetString()!);
        var keptId = DatasetId.Parse(kept.GetProperty("id").GetString()!);
        var search = fixture.Host.App.Services.GetRequiredService<ISearchIndexProvider>();
        await search.EnsureCollectionAsync(new CollectionSpec(CollectionName.Chunks(64), [FieldSpec.Keyword(IndexFields.Id), FieldSpec.Text(IndexFields.Text)]), Cancellation);
        var index = search.GetIndex(CollectionName.Chunks(64));
        await index.UpsertAsync([Chunk("doomed-1", workspace, doomedId), Chunk("kept-1", workspace, keptId)], Cancellation);

        var early = await PurgeAsync(workspace, doomedId);
        await SendAsync<JsonElement>(owner, HttpMethod.Delete, $"api/v1/datasets/{doomedId}", expected: HttpStatusCode.NoContent);
        var purged = await PurgeAsync(workspace, doomedId);
        var again = await PurgeAsync(workspace, doomedId);

        early.Should().BeOfType<FailedJobOutcome>("a dataset that is not deleted is never purged");
        purged.Should().Be(JobOutcome.Completed);
        again.Should().Be(JobOutcome.Completed);
        (await index.GetAsync(new IndexScope(workspace, doomedId), "doomed-1", FieldSelection.All, Cancellation)).Should().BeNull();
        (await index.GetAsync(new IndexScope(workspace, keptId), "kept-1", FieldSelection.All, Cancellation)).Should().NotBeNull("another dataset's records stay");
        (await RowExistsAsync(workspace, doomedId)).Should().BeFalse();
        (await RowExistsAsync(workspace, keptId)).Should().BeTrue();
    }

    [Fact]
    public async Task A_dataset_whose_dimension_has_no_collection__is_purged_all_the_same()
    {
        using var owner = await fixture.OwnerAsync();
        var (dataset, _) = await CreateAsync(owner, new { name = UniqueName("Unindexed") });
        var workspace = WorkspaceId.Parse(fixture.Team);
        var id = DatasetId.Parse(dataset.GetProperty("id").GetString()!);
        await fixture.Host.App.Services.GetRequiredService<ISearchIndexProvider>().DropCollectionAsync(CollectionName.Chunks(64), Cancellation);
        await SendAsync<JsonElement>(owner, HttpMethod.Delete, $"api/v1/datasets/{id}", expected: HttpStatusCode.NoContent);

        (await PurgeAsync(workspace, id)).Should().Be(JobOutcome.Completed);
        (await RowExistsAsync(workspace, id)).Should().BeFalse();
    }

    [Fact]
    public async Task A_purge__removes_the_documents_and_their_references__and_a_blob_another_dataset_shares_survives()
    {
        using var owner = await fixture.OwnerAsync();
        var (doomed, _) = await CreateAsync(owner, new { name = UniqueName("Doomed with documents") });
        var (kept, _) = await CreateAsync(owner, new { name = UniqueName("Kept with documents") });
        var workspace = WorkspaceId.Parse(fixture.Team);
        var doomedId = DatasetId.Parse(doomed.GetProperty("id").GetString()!);
        var shared = System.Text.Encoding.UTF8.GetBytes($"shared {IdFactory.System.NewGuid():N}");
        var only = System.Text.Encoding.UTF8.GetBytes($"only {IdFactory.System.NewGuid():N}");
        (await UploadAsync(owner, doomedId.ToString(), [("shared.txt", shared), ("only.txt", only)])).StatusCode.Should().Be(HttpStatusCode.Created);
        (await UploadAsync(owner, kept.GetProperty("id").GetString()!, [("shared.txt", shared)])).StatusCode.Should().Be(HttpStatusCode.Created);

        await SendAsync<JsonElement>(owner, HttpMethod.Delete, $"api/v1/datasets/{doomedId}", expected: HttpStatusCode.NoContent);
        (await PurgeAsync(workspace, doomedId)).Should().Be(JobOutcome.Completed);

        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(workspace);
        var context = scope.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
        var sharedSha = PrismRag.SharedKernel.ContentHash.OfBytes(shared).ToHex();
        var onlySha = PrismRag.SharedKernel.ContentHash.OfBytes(only).ToHex();
        (await context.Documents.AnyAsync(document => document.DatasetId == doomedId, Cancellation)).Should().BeFalse();
        (await context.Blobs.SingleAsync(blob => blob.Sha256 == sharedSha, Cancellation)).RefCount.Should().Be(1, "the other dataset still refers to it");
        (await context.Blobs.SingleAsync(blob => blob.Sha256 == onlySha, Cancellation)).RefCount.Should().Be(0, "the collector removes it after its grace period");
    }
}
