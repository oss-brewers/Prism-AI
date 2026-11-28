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
