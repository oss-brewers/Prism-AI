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
        using var acting = WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team));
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
