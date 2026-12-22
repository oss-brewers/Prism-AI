using System.Collections.Concurrent;
using System.Net;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Search;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Models;

namespace PrismRag.Ingestion.Tests;

/// <summary>
/// Upload, ingestion and search on the API host with the parsers and chunkers the hosts ship (exit criterion 1 of
/// Phase 3): every format ends succeeded, its records are its chunks, and lexical and vector queries find its passages.
/// </summary>
[Trait("Category", "Integration")]
public sealed class IngestionEndToEndTests
{
    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", name));

    [Fact]
    public async Task Every_format__is_parsed_chunked_embedded_and_indexed__and_found_by_lexical_and_vector_queries()
    {
        await using var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true);
        using var owner = await host.OwnerAsync();
        var files = new (string Name, byte[] Content)[]
        {
            ("notes.txt", Encoding.UTF8.GetBytes("The quokka smiles at visitors on Rottnest Island.\n\nIt is a small marsupial.")),
            ("guide.md", Encoding.UTF8.GetBytes("# Setup\n\nInstall the zanzibar toolkit before you begin.\n\n## Use\n\nRun it daily.")),
            ("prices.csv", Encoding.UTF8.GetBytes("item,price\nmarmalade,3.50\nbiscuits,2.10\n")),
            ("report.pdf", Fixture("report.pdf")),
            ("headings-and-lists.docx", Fixture("headings-and-lists.docx")),
            ("people.xlsx", Fixture("people.xlsx")),
            ("article.html", Fixture("article.html")),
        };

        var uploaded = await host.UploadFilesAsync(owner, files);
        var settled = await host.SettledAsync(owner);

        settled.Values.Select(document => (document.GetProperty("name").GetString(), document.GetProperty("status").GetString()))
            .Should().OnlyContain(document => document.Item2 == "succeeded", string.Join("; ", settled.Values.Select(document => document.ToString())));
        foreach (var (name, id) in uploaded)
        {
            var document = settled[id];
            var records = await host.RecordsAsync(id);
            var chunks = document.GetProperty("stats").GetProperty("chunks").GetInt32();
            chunks.Should().BePositive($"{name} has chunks");
            records.Should().HaveCount(chunks, $"the records of {name} are its chunks").And.OnlyContain(record => record.Generation == document.GetProperty("activeGeneration").GetInt32());
        }

        var search = host.Host.App.Services.GetRequiredService<ISearchIndexProvider>().GetIndex(CollectionName.Chunks(64));
        var scope = new IndexScope(WorkspaceId.Parse(host.Team), DatasetId.Parse(host.Dataset));
        var lexical = await search.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new WeightedTerm("zanzibar")] } }, TestContext.Current.CancellationToken);
        var query = new HashEmbeddingGenerator(64).Embed("The quokka smiles at visitors on Rottnest Island.");
        var dense = await search.SearchAsync(new SearchRequest(scope) { Dense = new DenseQuery(query, K: 3) }, TestContext.Current.CancellationToken);

        lexical.Hits.Select(hit => hit.Record.Document?.ToString()).Should().Contain(uploaded["guide.md"]);
        dense.Hits[0].Record.Document?.ToString().Should().Be(uploaded["notes.txt"]);
    }
}

/// <summary>
/// The done-when of WP-5.5: a document with a figure, ingested with vision enhancement on, has a chunk that names the
/// figure's image and carries the vision model's description, and the image is served by the API.
/// </summary>
[Trait("Category", "Integration")]
public sealed class FigureDescriptionEndToEndTests
{
    [Fact]
    public async Task A_figure__is_chunked_with_its_image_and_its_description_and_the_image_is_served()
    {
        var completions = new PrismRag.Testing.ApiHost.ScriptedCompletions { ScriptRetrieval = false };
        completions.Features.Add(PrismRag.Ingestion.Pipeline.VisionEnhancementStep.Feature);
        completions.Chats.Enqueue(new ScriptedChatClient().Reply("A diagram of the cooling loop of the plant."));
        await using var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true, configure: completions.Configure);
        using var owner = await host.OwnerAsync();
        using (var read = await owner.Http.GetAsync(new Uri($"api/v1/datasets/{host.Dataset}", UriKind.Relative), TestContext.Current.CancellationToken))
        {
            using var patch = new HttpRequestMessage(HttpMethod.Patch, new Uri($"api/v1/datasets/{host.Dataset}", UriKind.Relative)) { Content = System.Net.Http.Json.JsonContent.Create(new { parser = new { vision = new { enabled = true } } }) };
            patch.Headers.IfMatch.Add(read.Headers.ETag!);
            using var patched = await owner.Http.SendAsync(patch, TestContext.Current.CancellationToken);
            patched.StatusCode.Should().Be(HttpStatusCode.OK, await patched.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        var uploaded = await host.UploadFilesAsync(owner, [("plant.docx", await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Fixtures", "image-header-footer.docx"), TestContext.Current.CancellationToken))]);
        var settled = await host.SettledAsync(owner);
        var document = uploaded["plant.docx"];

        settled[document].GetProperty("status").GetString().Should().Be("succeeded", settled[document].ToString());
        var (status, chunks) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{host.Dataset}/documents/{document}/chunks");
        status.Should().Be(HttpStatusCode.OK, chunks.ToString());
        var figure = (chunks.ValueKind == System.Text.Json.JsonValueKind.Array ? chunks : chunks.GetProperty("items")).EnumerateArray()
            .Single(chunk => chunk.TryGetProperty("imageId", out var image) && image.ValueKind == System.Text.Json.JsonValueKind.String);
        figure.GetProperty("text").GetString().Should().Contain("A diagram of the cooling loop of the plant.");
        using var served = await owner.Http.GetAsync(new Uri($"api/v1/datasets/{host.Dataset}/documents/{document}/images/{figure.GetProperty("imageId").GetString()}", UriKind.Relative), TestContext.Current.CancellationToken);
        served.StatusCode.Should().Be(HttpStatusCode.OK);
        served.Content.Headers.ContentType!.MediaType.Should().StartWith("image/");
        completions.ChatRequests.Should().Be(1, "one figure was described");
    }
}

/// <summary>
/// Re-parsing under continuous query load (exit criterion 3 of Phase 3, FR-ING-005): while a document is parsed again and
/// again, every query that applies the transition set sees exactly one complete generation of it, never none and never a mix.
/// </summary>
[Trait("Category", "Integration")]
public sealed class ReparseUnderLoadTests
{
    [Fact]
    public async Task Every_response_while_a_document_is_reparsed__holds_exactly_one_complete_generation()
    {
        await using var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true);
        using var owner = await host.OwnerAsync();
        var text = string.Join("\n\n", Enumerable.Range(0, 150).Select(index => $"Paragraph {index} about the lighthouse keeper and the storm, told again with more words each time."));
        var document = (await host.UploadFilesAsync(owner, [("story.txt", Encoding.UTF8.GetBytes(text))])).Single().Value;
        var first = (await host.SettledAsync(owner))[document];
        first.GetProperty("status").GetString().Should().Be("succeeded");
        var expected = first.GetProperty("stats").GetProperty("chunks").GetInt32();
        expected.Should().BeGreaterThan(2, "a document of several chunks can be seen in part");

        var services = host.Host.App.Services;
        var index = services.GetRequiredService<ISearchIndexProvider>().GetIndex(CollectionName.Chunks(64));
        var transitions = services.GetRequiredService<ITransitionSetProvider>();
        var workspace = WorkspaceId.Parse(host.Team);
        var dataset = DatasetId.Parse(host.Dataset);
        var scope = new IndexScope(workspace, dataset);
        var documentId = DocumentId.Parse(document);
        var seen = new ConcurrentBag<(int Count, int Generations)>();
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);

        async Task QueryLoopAsync()
        {
            while (!stop.IsCancellationRequested)
            {
                using (WorkspaceScope.Begin(workspace))
                {
                    // As retrieval does: load the transition set first, then search, and drop what it hides.
                    var set = await transitions.GetAsync([dataset], CancellationToken.None);
                    var response = await index.SearchAsync(new SearchRequest(scope) { Lexical = new LexicalQuery { Terms = [new WeightedTerm("lighthouse")] }, Filter = Filter.Eq(IndexFields.DocumentId, document), Limit = 200 }, CancellationToken.None);
                    var visible = response.Hits.Select(hit => hit.Record).Where(record => set.IsVisible(record.Document, record.Generation)).ToList();
                    seen.Add((visible.Count, visible.Select(record => record.Generation).Distinct().Count()));
                }

                await Task.Delay(5, CancellationToken.None);
            }
        }

        var loops = Enumerable.Range(0, 20).Select(_ => Task.Run(QueryLoopAsync, CancellationToken.None)).ToList();
        for (var reparse = 0; reparse < 10; reparse++)
        {
            var (status, body) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{host.Dataset}/documents:parse", new { documentIds = new[] { document } });
            status.Should().Be(HttpStatusCode.Accepted, body.ToString());
            (await host.SettledAsync(owner))[document].GetProperty("status").GetString().Should().Be("succeeded");
        }

        await stop.CancelAsync();
        await Task.WhenAll(loops);
        var last = (await host.SettledAsync(owner))[document];

        last.GetProperty("activeGeneration").GetInt32().Should().Be(11);
        seen.Should().HaveCountGreaterThan(100);
        seen.Where(response => response.Count != expected || response.Generations != 1).Distinct().Should().BeEmpty($"a response never holds a partial, an empty or a mixed document of {expected} chunks");
        (await host.RecordsAsync(document)).Should().HaveCount(expected).And.OnlyContain(record => record.Generation == 11);
        _ = documentId;
    }
}
