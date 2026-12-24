using System.Text;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Tests;

/// <summary>
/// Retrieval on the API host with the PostgreSQL search store (WP-4.3): documents are uploaded, parsed, chunked,
/// embedded and indexed by the real pipeline, and then retrieved through <see cref="IRetrievalService"/> as their owner,
/// with the scenarios the in-memory tests of the Retrieval module run.
/// </summary>
[Trait("Category", "Integration")]
public sealed class RetrievalOnPostgresTests
{
    private static readonly (string Name, byte[] Content)[] _corpus =
    [
        ("forms.txt", Encoding.UTF8.GetBytes("Form RX-4471 must be filed by the end of March.\n\nLate filings are charged a fee.")),
        ("canteen.txt", Encoding.UTF8.GetBytes("The canteen opens at eight and closes at three.")),
        ("leave.txt", Encoding.UTF8.GetBytes("Parental leave lasts twenty weeks and may be shared between parents.")),
    ];

    private static async Task<(IngestionApiHost Host, Dictionary<string, string> Documents, UserId Owner)> CorpusAsync()
    {
        var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true);
        using var owner = await host.OwnerAsync();
        var documents = await host.UploadFilesAsync(owner, _corpus);
        var settled = await host.SettledAsync(owner);
        settled.Values.Should().OnlyContain(document => document.GetProperty("status").GetString() == "succeeded");
        var (_, profile) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/me");
        return (host, documents, UserId.Parse(profile.GetProperty("id").GetString()!));
    }

    private static async Task<RetrievalResponse> RetrieveAsync(IngestionApiHost host, UserId owner, string question, Func<RetrievalSettings, RetrievalSettings>? settings = null)
    {
        await using var scope = host.Host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(WorkspaceId.Parse(host.Team), owner, WorkspaceRole.Owner);
        var request = new RetrievalRequest(question, [DatasetId.Parse(host.Dataset)]) { Settings = settings?.Invoke(RetrievalSettings.Default) ?? RetrievalSettings.Default };
        var result = await scope.ServiceProvider.GetRequiredService<IRetrievalService>().RetrieveAsync(request, TestContext.Current.CancellationToken);
        result.IsSuccess.Should().BeTrue(result.IsSuccess ? string.Empty : result.Error.Message);
        return result.Value;
    }

    [Fact]
    public async Task Keyword_and_vector_matches__thresholds__weights__scores_and_aggregates__on_the_postgres_store()
    {
        var (host, documents, owner) = await CorpusAsync();
        await using var _ = host;

        var keyword = await RetrieveAsync(host, owner, "RX-4471 filing", settings => settings with { SimilarityThreshold = 0 });
        var semantic = await RetrieveAsync(host, owner, "Parental leave lasts twenty weeks and may be shared between parents.", settings => settings with { KeywordWeight = 0, SimilarityThreshold = 0.5 });
        var nothing = await RetrieveAsync(host, owner, "RX-4471 filing", settings => settings with { SimilarityThreshold = 1 });
        var byKeyword = await RetrieveAsync(host, owner, "canteen opens filed", settings => settings with { KeywordWeight = 1, SimilarityThreshold = 0 });

        keyword.Chunks[0].Document.ToString().Should().Be(documents["forms.txt"]);
        keyword.Chunks[0].KeywordSimilarity.Should().BePositive();
        keyword.Chunks[0].DocumentName.Should().Be("forms.txt");
        keyword.Chunks[0].HighlightedText.Should().Contain("<em>");
        keyword.Documents.Should().Contain(aggregate => aggregate.Document.ToString() == documents["forms.txt"] && aggregate.Name == "forms.txt");
        semantic.Chunks.Should().ContainSingle().Which.Document.ToString().Should().Be(documents["leave.txt"]);
        semantic.Chunks[0].SemanticSimilarity.Should().BeGreaterThan(0.95, "the chunk's vector is its text's, with a little of the file name blended in");
        nothing.Chunks.Should().BeEmpty();
        byKeyword.Chunks.Select(chunk => chunk.KeywordSimilarity).Should().BeInDescendingOrder();
    }
}
