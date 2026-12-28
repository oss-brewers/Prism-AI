using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;
using PrismRag.Abstractions.Retrieval;

namespace PrismRag.Ingestion.Tests;

/// <summary>
/// Every step of the retrieval pipeline on the PostgreSQL search store (WP-5.10): a corpus ingested by the real pipeline
/// with child chunks and the built-in metadata, then retrieved with a manual and an automatic metadata filter, parent
/// expansion, a rerank model, the multi-turn rewrite, keyword analysis and cross-language expansion, each scripted.
/// </summary>
[Trait("Category", "Integration")]
public sealed class RetrievalFullPipelineTests
{
    private static readonly (string Name, byte[] Content)[] _corpus =
    [
        ("forms.txt", Encoding.UTF8.GetBytes("Form RX-4471 must be filed by the end of March.\nLate filings are charged a fee.")),
        ("canteen.txt", Encoding.UTF8.GetBytes("The canteen opens at eight and closes at three.")),
        ("leave.txt", Encoding.UTF8.GetBytes("Parental leave lasts twenty weeks and may be shared between parents.")),
    ];

    private sealed class LengthReranker : IReranker
    {
        public int Calls { get; private set; }

        public Task<IReadOnlyList<RerankScore>> RerankAsync(string query, IReadOnlyList<string> documents, RerankOptions? options = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            return Task.FromResult<IReadOnlyList<RerankScore>>([.. documents.Select((document, index) => new RerankScore(index, document.Length / 100.0))]);
        }
    }

    [Fact]
    public async Task Every_step__runs_on_the_postgres_store()
    {
        var completions = new PrismRag.Testing.ApiHost.ScriptedCompletions { ScriptRetrieval = false };
        foreach (var feature in new[] { PrismRag.Abstractions.Models.ModelFeatures.RetrievalRewrite, PrismRag.Abstractions.Models.ModelFeatures.RetrievalExpand, PrismRag.Abstractions.Models.ModelFeatures.RetrievalFilter })
        {
            completions.Features.Add(feature);
        }

        var reranker = new LengthReranker();
        completions.Reranker = reranker;
        await using var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true, configure: completions.Configure, extra: new Dictionary<string, string?>
        {
            ["Prism:Rag:Plugins:Load:Enabled:7"] = "enrichment.builtin",
        }, plugins: [typeof(PrismRag.Plugins.Enrichment.EnrichmentPlugin).Assembly, .. PrismRag.Testing.ApiHost.ScriptedCompletions.Plugins]);
        using var owner = await host.OwnerAsync();
        var (saved, draft) = await IngestionApiHost.SendAsync(owner, HttpMethod.Put, "api/v1/templates/ingestion/child-chunks/draft", new
        {
            baseHash = (string?)null,
            document = new { template = "prism.rag/1.0", kind = "ingestion", extends = "builtin/general@1", stages = new { chunk = new { chunker = "token", chunkSize = 512, overlapPercent = 0, delimiters = "\n.", childDelimiters = "." } } },
        });
        saved.Should().Be(HttpStatusCode.OK, draft.ToString());
        var (published, version) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/templates/ingestion/child-chunks:publish", new { draftHash = draft.GetProperty("draftHash").GetString() });
        published.Should().Be(HttpStatusCode.OK, version.ToString());
        var (pinned, pins) = await IngestionApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/datasets/{host.Dataset}/templates", new { templates = new[] { "child-chunks" } });
        pinned.Should().Be(HttpStatusCode.OK, pins.ToString());
        using (var read = await owner.Http.GetAsync(new Uri($"api/v1/datasets/{host.Dataset}", UriKind.Relative), TestContext.Current.CancellationToken))
        {
            using var patch = new HttpRequestMessage(HttpMethod.Patch, new Uri($"api/v1/datasets/{host.Dataset}", UriKind.Relative))
            {
                Content = System.Net.Http.Json.JsonContent.Create(new
                {
                    settings = new { builtInMetadata = new[] { "file_name" } },
                }),
            };
            patch.Headers.IfMatch.Add(read.Headers.ETag!);
            using var patched = await owner.Http.SendAsync(patch, TestContext.Current.CancellationToken);
            patched.StatusCode.Should().Be(HttpStatusCode.OK, await patched.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        await host.UploadFilesAsync(owner, _corpus);
        (await host.SettledAsync(owner)).Values.Should().OnlyContain(document => document.GetProperty("status").GetString() == "succeeded");
        var user = host.Host.Identities[IngestionApiHost.Email].Id;

        async Task<RetrievalResponse> RetrieveAsync(string question, Func<RetrievalSettings, RetrievalSettings> settings, IReadOnlyList<RetrievalTurn>? history = null)
        {
            await using var scope = host.Host.App.Services.CreateAsyncScope();
            using var acting = WorkspaceScope.Begin(TenantId.Parse(host.Team), user, WorkspaceRole.Owner);
            var request = new RetrievalRequest(question, [DatasetId.Parse(host.Dataset)]) { Settings = settings(RetrievalSettings.Default with { SimilarityThreshold = 0 }), History = history, IncludeTrace = true };
            var result = await scope.ServiceProvider.GetRequiredService<IRetrievalService>().RetrieveAsync(request, TestContext.Current.CancellationToken);
            result.IsSuccess.Should().BeTrue(result.IsSuccess ? string.Empty : result.Error.Message);
            return result.Value;
        }

        static IReadOnlyList<string> Notes(RetrievalResponse response, string step) => response.Trace!.Steps.Single(candidate => candidate.Id == step).Notes;

        static string? FileOf(RankedChunk chunk) => chunk.Metadata is JsonElement { ValueKind: JsonValueKind.Object } metadata && metadata.TryGetProperty("file_name", out var name) ? name.GetString() : null;

        // A manual filter on the built-in metadata, applied in the store.
        var leave = await RetrieveAsync("canteen leave form", settings => settings with { MetadataFilter = new MetadataFilterSettings("manual", [new MetadataCondition("file_name", "=", JsonSerializer.SerializeToElement("leave.txt"))]) });
        leave.Chunks.Should().NotBeEmpty();
        leave.Chunks.Select(FileOf).Should().OnlyContain(name => name == "leave.txt");
        Notes(leave, "retrieval.metadata-filter").Should().Contain(note => note.Contains("in the store", StringComparison.Ordinal));

        // A child found is replaced by its parent; without expansion the child comes back.
        var parent = await RetrieveAsync("late filings fee", settings => settings);
        var child = await RetrieveAsync("late filings fee", settings => settings with { ExpandParents = false });
        parent.Chunks[0].Kind.Should().Be("text");
        parent.Chunks[0].Text.Should().Contain("Form RX-4471").And.Contain("Late filings");
        child.Chunks[0].Kind.Should().Be("child");

        // A rerank model scores the candidates.
        var reranked = await RetrieveAsync("canteen leave form", settings => settings with { RerankModel = "rerank@main@scripted" });
        reranker.Calls.Should().Be(1);
        Notes(reranked, "retrieval.ranking").Should().Contain(note => note.Contains("scored", StringComparison.Ordinal));

        // The multi-turn rewrite, keyword analysis and cross-language expansion, each with a scripted model.
        completions.Chats.Enqueue(new ScriptedChatClient().Reply("""{"question": "When does the canteen close?"}"""));
        var rewritten = await RetrieveAsync("When does it close?", settings => settings with { MultiTurn = true }, [new RetrievalTurn("user", "Tell me about the canteen."), new RetrievalTurn("assistant", "It opens at eight.")]);
        Notes(rewritten, "retrieval.rewrite").Single().Should().Contain("When does the canteen close?");
        rewritten.Chunks[0].Text.Should().Contain("canteen");

        completions.Chats.Enqueue(new ScriptedChatClient().Reply("""{"terms": ["parental leave"]}"""));
        var keywords = await RetrieveAsync("time off for new parents", settings => settings with { KeywordAnalysis = true });
        Notes(keywords, "retrieval.expansion").Single().Should().Contain("parental leave");
        keywords.Chunks.Should().Contain(chunk => chunk.Text.Contains("Parental leave", StringComparison.Ordinal));

        completions.Chats.Enqueue(new ScriptedChatClient().Reply("""{"de": "Kantine"}"""));
        var translated = await RetrieveAsync("canteen", settings => settings with { CrossLanguages = ["de"] });
        Notes(translated, "retrieval.expansion").Single().Should().Contain("de");

        // An automatic metadata filter drawn from the question.
        completions.Chats.Enqueue(new ScriptedChatClient().Reply("""{"conditions": [{"key": "file_name", "operator": "=", "value": "canteen.txt"}]}"""));
        var automatic = await RetrieveAsync("what does canteen.txt say about the leave form", settings => settings with { MetadataFilter = new MetadataFilterSettings("auto") });
        automatic.Chunks.Should().NotBeEmpty();
        automatic.Chunks.Select(FileOf).Should().OnlyContain(name => name == "canteen.txt");
    }
}
