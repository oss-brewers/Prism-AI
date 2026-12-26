using System.Net;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Text;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;

namespace PrismRag.Ingestion.Tests;

/// <summary>
/// FR-IDX-006: a Chinese query without spaces matches Chinese content, on each search plugin (WP-5.14). A dataset in
/// Chinese is parsed and indexed with the CJK analyser enabled; its question finds its chunk through the whole retrieval
/// pipeline, and the store's own lexical leg finds it by the terms the analyser makes of the question.
/// </summary>
[Trait("Category", "Integration")]
[Collection(MaintenanceCollection.Name)]
public sealed class CjkRetrievalTests
{
    private const string Solar = "我们的工厂使用太阳能发电，每年节省大量电费。";
    private const string Wind = "沿海地区建设了许多风力涡轮机。";

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("postgres")]
    [InlineData("qdrant")]
    public async Task A_Chinese_query_without_spaces__matches_Chinese_content(string store)
    {
        var settings = new Dictionary<string, string?> { ["Prism:Rag:Plugins:Load:Enabled:9"] = "analysis.cjk" };
        if (store == "qdrant")
        {
            settings["Prism:Rag:Plugins:Load:Enabled:7"] = "search.qdrant";
            settings["Prism:Rag:Plugins:SearchIndex:Provider"] = "qdrant";
            settings["Prism:Rag:Plugins:Catalogue:search.qdrant:Endpoint"] = (await QdrantTestServer.EndpointAsync()).ToString();
            settings["Prism:Rag:Plugins:Catalogue:search.qdrant:Timeout"] = "00:03:00";
        }

        await using var host = await IngestionApiHost.StartAsync(
            runsJobs: true,
            realPipeline: true,
            extra: settings,
            plugins: [typeof(PrismRag.Plugins.Analysis.Cjk.AnalysisCjkPlugin).Assembly, typeof(PrismRag.Plugins.Search.Qdrant.SearchQdrantPlugin).Assembly],
            postgresSearch: store == "postgres");
        using var owner = await host.OwnerAsync();
        var (created, body) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = "中文资料", language = "zh", embeddingModel = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" });
        created.Should().Be(HttpStatusCode.Created, body.ToString());
        var dataset = body.GetProperty("id").GetString()!;
        await host.UploadFilesAsync(owner, [("solar.txt", System.Text.Encoding.UTF8.GetBytes(Solar)), ("wind.txt", System.Text.Encoding.UTF8.GetBytes(Wind))], dataset: dataset);
        // The documents settle within more than the store's own time-out of three minutes, so that a store slowed by a
        // shared Docker engine fails the run, which the test then sees, rather than the wait (D-R1-21).
        (await host.SettledAsync(owner, within: TimeSpan.FromMinutes(5), dataset: dataset)).Values.Should().OnlyContain(document => document.GetProperty("status").GetString() == "succeeded");

        var (status, answer) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/retrieval", new { question = "太阳能发电", datasets = new[] { dataset }, settings = new { keywordWeight = 1.0, similarityThreshold = 0.05 } });
        var search = host.Host.App.Services.GetRequiredService<ISearchIndexProvider>();
        var analyzer = host.Host.App.Services.GetRequiredService<AnalyzerRegistry>().For("zh");
        var terms = analyzer.Analyze("太阳能发电", AnalysisMode.Query).Select(token => new WeightedTerm(token.Text)).ToList();
        var found = await search.GetIndex(CollectionName.Chunks(64)).SearchAsync(
            new SearchRequest(new IndexScope(WorkspaceId.Parse(host.Team), DatasetId.Parse(dataset))) { Lexical = new LexicalQuery { Terms = terms } }, Cancellation);

        status.Should().Be(HttpStatusCode.OK, answer.ToString());
        search.Key.Should().Be(store);
        terms.Select(term => term.Text).Should().Equal("太阳能", "发电");
        var chunks = answer.GetProperty("chunks").EnumerateArray().ToList();
        chunks.Should().NotBeEmpty(answer.ToString());
        chunks[0].GetProperty("text").GetString().Should().Contain("太阳能发电");
        chunks[0].GetProperty("keywordSimilarity").GetDouble().Should().BePositive();
        found.Hits.Select(hit => (string?)hit.Record.Fields[IndexFields.Text]).Should().ContainSingle().Which.Should().Contain("太阳能", "the store's own lexical leg matches the words of Chinese text written without spaces");
    }
}
