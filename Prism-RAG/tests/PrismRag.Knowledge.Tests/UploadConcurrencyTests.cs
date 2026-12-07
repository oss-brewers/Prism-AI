using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Tests;

/// <summary>
/// An upload into a dataset whose documents are being ingested (WP-9.9, found by the load suite): ingestion counts each
/// document's chunks in the dataset's row while the upload counts its documents in the same row. The upload read the row
/// before the ingestion changed it, and its save failed with a concurrency conflict, answered as a server error.
/// </summary>
[Trait("Category", "Component")]
[Collection(KnowledgeDatabaseCollection.Name)]
public sealed class UploadConcurrencyTests(KnowledgeHost fixture) : IClassFixture<KnowledgeHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_upload_while_ingestion_counts_the_dataset__succeeds__and_keeps_both_counts()
    {
        var dataset = DatasetId.Parse(await Uploads.DatasetAsync(fixture, "Concurrent"));
        await using var scope = fixture.Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(WorkspaceId.Parse(fixture.Team));
        var uploader = scope.ServiceProvider.GetRequiredService<DocumentUploader>();

        var uploaded = await uploader.UploadAsync(dataset, FilesAsync(dataset, Cancellation), autoParse: false, expectedSha256: null, Cancellation);

        uploaded.IsSuccess.Should().BeTrue(uploaded.IsFailure ? uploaded.Error.Message : string.Empty);
        var stats = await Uploads.InWorkspaceAsync(fixture, context => context.Datasets.Where(row => row.Id == dataset).Select(row => row.Stats).SingleAsync(Cancellation));
        stats.Documents.Should().Be(1, "the upload's document is counted");
        stats.Chunks.Should().Be(7, "the ingestion's chunks, counted meanwhile, are kept");
        stats.Bytes.Should().Be(Uploads.Text("# Note\n\nWritten while another document was indexed.").Length);
    }

    // Before the upload's first file arrives, ingestion activates another document's generation and counts its chunks.
    private async IAsyncEnumerable<UploadedFile> FilesAsync(DatasetId dataset, [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        await using (var ingestion = fixture.Host.App.Services.CreateAsyncScope())
        {
            var context = ingestion.ServiceProvider.GetRequiredService<KnowledgeDbContext>();
            var row = await context.Datasets.SingleAsync(candidate => candidate.Id == dataset, cancellationToken);
            row.RecordStats(row.Stats with { Chunks = row.Stats.Chunks + 7, Tokens = row.Stats.Tokens + 700 });
            await context.SaveChangesAsync(cancellationToken);
        }

        yield return new UploadedFile("note.md", new MemoryStream(Uploads.Text("# Note\n\nWritten while another document was indexed.")));
    }
}
