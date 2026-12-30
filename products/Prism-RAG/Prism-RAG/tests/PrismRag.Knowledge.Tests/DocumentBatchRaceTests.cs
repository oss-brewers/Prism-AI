using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel.Ids;
using static PrismRag.Knowledge.Tests.KnowledgeHost;

namespace PrismRag.Knowledge.Tests;

/// <summary>
/// A batch on documents whose rows change while it runs, as ingestion changes a document's state: the batch reads them
/// again and makes its change, rather than failing on a version the caller never named.
/// </summary>
[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class DocumentBatchRaceTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    /// <summary>A clock that runs a change the first times it is read, between the batch's read and its save.</summary>
    private sealed class RacingClock(Func<Task> race, int races) : TimeProvider
    {
        public int Reads { get; private set; }

        public override DateTimeOffset GetUtcNow()
        {
            if (Reads++ < races)
            {
                race().GetAwaiter().GetResult();
            }

            return System.GetUtcNow();
        }
    }

    private async Task<(DatasetId Dataset, DocumentId Document)> DocumentAsync(string stem)
    {
        using var owner = await fixture.OwnerAsync();
        var dataset = await Uploads.DatasetAsync(fixture, stem);
        using var response = await UploadAsync(owner, dataset, [($"{stem}.txt", Uploads.Text($"{stem} text"))]);
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        var document = (await Uploads.JsonAsync(response)).EnumerateArray().Single().GetProperty("id").GetString()!;
        return (DatasetId.Parse(dataset), DocumentId.Parse(document));
    }

    // Changes the document's row from another context, as the ingestion worker does.
    private Task Touch(DocumentId document) => Uploads.InWorkspaceAsync(fixture, async context =>
    {
        var row = await context.Documents.SingleAsync(found => found.Id == document, Cancellation);
        row.SetEnabled(!row.Enabled, TimeProvider.System.GetUtcNow());
        return await context.SaveChangesAsync(Cancellation);
    });

    private async Task<SharedKernel.Result<DocumentBatchResponse>> BatchAsync(DatasetId dataset, string action, DocumentId document, RacingClock clock)
    {
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(TenantId.Parse(fixture.Team));
        var services = scope.ServiceProvider;
        var handler = new DocumentBatchHandler(services.GetRequiredService<KnowledgeDbContext>(), services.GetRequiredService<DocumentRemover>(), clock);
        return await handler.HandleAsync(new DocumentBatchCommand(dataset, new DocumentBatchRequest(action, [document])), Cancellation);
    }

    [Fact]
    public async Task A_delete_that_loses_a_race_with_a_change_of_the_document__reads_it_again_and_deletes_it()
    {
        var (dataset, document) = await DocumentAsync("Race");
        var clock = new RacingClock(() => Touch(document), races: 1);

        var result = await BatchAsync(dataset, "delete", document, clock);

        result.IsSuccess.Should().BeTrue(result.IsSuccess ? string.Empty : result.Error.Message);
        result.Value.Affected.Should().Be(1);
        clock.Reads.Should().Be(2, "the first save lost the race and the batch ran again");
        (await Uploads.InWorkspaceAsync(fixture, context => context.Documents.AnyAsync(found => found.Id == document, Cancellation))).Should().BeFalse();
    }

    /// <summary>
    /// D-R1-55: the prune of a link removes the documents of items gone through the document sink, which failed when
    /// ingestion changed the dataset's counts between its read and its save (a document the sync before had changed was
    /// being indexed); the prune's run ended failed with nothing removed.
    /// </summary>
    [Fact]
    public async Task A_connector_s_removal_that_loses_a_race_with_a_change_of_the_dataset__reads_it_again_and_removes_the_document()
    {
        var (dataset, document) = await DocumentAsync("Pruned");
        var clock = new RacingClock(
            () => Uploads.InWorkspaceAsync(fixture, context => context.Database.ExecuteSqlAsync($"UPDATE datasets SET updated_at = updated_at WHERE id = {dataset.Value}", Cancellation)),
            races: 1);

        SharedKernel.Result<int> result;
        await using (var scope = fixture.Host.App.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(TenantId.Parse(fixture.Team)))
        {
            var services = scope.ServiceProvider;
            var remover = new DocumentRemover(services.GetRequiredService<KnowledgeDbContext>(), services.GetRequiredService<Abstractions.Search.ISearchIndexProvider>(), clock);
            result = await ActivatorUtilities.CreateInstance<DocumentSink>(services, remover).RemoveAsync(dataset, [document], Cancellation);
        }

        result.IsSuccess.Should().BeTrue(result.IsSuccess ? string.Empty : result.Error.Message);
        result.Value.Should().Be(1);
        clock.Reads.Should().Be(2, "the first save lost the race and the removal ran again");
        (await Uploads.InWorkspaceAsync(fixture, context => context.Documents.AnyAsync(found => found.Id == document, Cancellation))).Should().BeFalse();
    }

    /// <summary>
    /// A sync that changed an item's access at the source while its document was still being indexed failed on the
    /// document's version: the run ended failed with nothing counted, and the job ran it again seconds later.
    /// </summary>
    [Fact]
    public async Task A_connector_s_change_of_access_that_loses_a_race_with_a_change_of_the_document__reads_it_again_and_sets_the_access()
    {
        var (dataset, document) = await DocumentAsync("Restricted");
        var clock = new RacingClock(() => Touch(document), races: 1);

        SharedKernel.Result<DocumentAccessUpdate> result;
        await using (var scope = fixture.Host.App.Services.CreateAsyncScope())
        using (WorkspaceScope.Begin(TenantId.Parse(fixture.Team)))
        {
            var services = scope.ServiceProvider;
            var access = ActivatorUtilities.CreateInstance<DocumentAccessWriter>(services, (TimeProvider)clock);
            result = await ActivatorUtilities.CreateInstance<DocumentSink>(services, access).SetAccessAsync(dataset, document, ["user:reader@example.com"], Cancellation);
        }

        result.IsSuccess.Should().BeTrue(result.IsSuccess ? string.Empty : result.Error.Message);
        result.Value.Changed.Should().BeTrue();
        clock.Reads.Should().Be(2, "the first save lost the race and the change of access ran again");
        (await Uploads.InWorkspaceAsync(fixture, context => context.Documents.SingleAsync(found => found.Id == document, Cancellation))).AccessPrincipals.Should().NotBeNullOrEmpty();
    }

    [Fact]
    public async Task A_batch_that_loses_every_race__answers_that_the_documents_changed__rather_than_failing()
    {
        var (dataset, document) = await DocumentAsync("Lost");
        var clock = new RacingClock(() => Touch(document), races: int.MaxValue);

        var result = await BatchAsync(dataset, "disable", document, clock);

        result.IsFailure.Should().BeTrue();
        result.Error.Code.Should().Be(PersistenceErrors.StaleCode);
        clock.Reads.Should().Be(5);
    }
}
