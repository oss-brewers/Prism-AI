using System.Net;
using System.Text.Json;

namespace PrismRag.Cli.Tests;

/// <summary>
/// <c>dataset</c>, <c>document</c>, <c>chunk</c> and <c>retrieve</c> (WP-3.13, WP-4.4) against a scripted deployment:
/// the pages a chunk is looked for in, the changes sent by hand, the entity tag of an update, the refusals turned into
/// messages and exit codes, and the tables a person reads.
/// </summary>
[Trait("Category", "Unit")]
public sealed class DatasetCommandsUnitTests : IDisposable
{
    private const string Datasets = """{"items":[{"id":"ds_1","name":"Handbook","embeddingModel":"e@main@openai","stats":{"documents":1,"chunks":2}}]}""";

    private const string Chunks = "/rag/v1/datasets/ds_1/documents/doc_1/chunks";

    private static readonly string _longText = string.Concat(Enumerable.Repeat("Annual leave is twenty-five days. ", 5));

    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("prismrag-datasets-");

    public void Dispose() => _folder.Delete(recursive: true);

    private static ScriptedDeployment Deployment() => new ScriptedDeployment().Json("GET /rag/v1/datasets", Datasets);

    private static JsonElement Json(CliResult result)
    {
        result.ExitCode.Should().Be(0, result.Error);
        using var document = JsonDocument.Parse(result.Output);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task Chunk_get__follows_the_pages_until_it_finds_the_chunk__and_says_when_the_document_has_none_of_that_id()
    {
        using var deployment = Deployment()
            .Json($"GET {Chunks}?limit=200", """{"items":[{"id":"chunk_1","ordinal":0,"tokenCount":5,"available":true,"text":"First."}],"nextCursor":"page 2"}""")
            .Json($"GET {Chunks}?limit=200&cursor=page%202", """{"items":[{"id":"chunk_2","ordinal":1,"tokenCount":7,"available":false,"text":"Second."}],"nextCursor":null}""");
        using var cli = await deployment.SignedInAsync();

        var first = await cli.RunAsync("chunk get Handbook doc_1 chunk_1");
        var second = await cli.RunAsync("chunk get Handbook doc_1 chunk_2");
        var json = Json(await cli.RunAsync("chunk get Handbook doc_1 chunk_2 -o json"));
        var missing = await cli.RunAsync("chunk get Handbook doc_1 chunk_9");

        first.Output.Should().Contain("#0 (5 tokens, available)").And.Contain("First.");
        second.Output.Should().Contain("#1 (7 tokens, not available)").And.Contain("Second.");
        json.GetProperty("id").GetString().Should().Be("chunk_2");
        missing.ExitCode.Should().Be(1);
        missing.Error.Should().Contain("The document has no chunk chunk_9; see prismrag chunk list.");
        deployment.Requests.Count(request => request.Query.Contains("cursor", StringComparison.Ordinal)).Should().Be(3, "each search past the first page reads the second");
    }

    [Fact]
    public async Task Chunk_update__sends_only_what_was_given__and_refuses_a_change_of_nothing()
    {
        using var deployment = Deployment().Json($"PATCH {Chunks}/chunk_1", """{"id":"chunk_1","text":"Edited"}""");
        using var cli = await deployment.SignedInAsync();

        var updated = await cli.RunAsync("chunk update Handbook doc_1 chunk_1 --text Edited --available false --keyword leave --keyword days --question How-long? --tag hr");
        var availability = await cli.RunAsync("chunk update Handbook doc_1 chunk_1 --available true");
        var nothing = await cli.RunAsync("chunk update Handbook doc_1 chunk_1");

        updated.ExitCode.Should().Be(0, updated.Error);
        updated.Output.Should().Contain("Updated the chunk chunk_1.");
        var patches = deployment.Requests.Where(request => request.Method == "PATCH").ToList();
        patches[0].Body.Should().Be("""{"text":"Edited","available":false,"keywords":["leave","days"],"questions":["How-long?"],"tags":["hr"]}""");
        availability.ExitCode.Should().Be(0);
        patches[1].Body.Should().Be("""{"available":true}""");
        nothing.ExitCode.Should().Be(2);
        nothing.Error.Should().Contain("Give --text, --available, --keyword, --question or --tag.");
        patches.Should().HaveCount(2);
    }

    [Fact]
    public async Task Chunk_delete_and_document_delete__need_yes__and_then_delete()
    {
        using var deployment = Deployment()
            .Json($"DELETE {Chunks}/chunk_1", string.Empty)
            .Json("DELETE /rag/v1/datasets/ds_1/documents/doc_1", string.Empty)
            .Json("DELETE /rag/v1/datasets/ds_1", string.Empty);
        using var cli = await deployment.SignedInAsync();

        var chunkRefused = await cli.RunAsync("chunk delete Handbook doc_1 chunk_1");
        var chunkDeleted = await cli.RunAsync("chunk delete Handbook doc_1 chunk_1 --yes");
        var documentRefused = await cli.RunAsync("document delete Handbook doc_1");
        var documentDeleted = await cli.RunAsync("document delete Handbook doc_1 --yes -o json");
        var datasetDeleted = await cli.RunAsync("dataset delete ds_1 --yes");

        chunkRefused.ExitCode.Should().Be(2);
        chunkRefused.Error.Should().Contain("Pass --yes to delete without a prompt.");
        chunkDeleted.Output.Should().Contain("Deleted the chunk chunk_1.");
        documentRefused.ExitCode.Should().Be(2);
        Json(documentDeleted).GetProperty("deleted").GetBoolean().Should().BeTrue();
        datasetDeleted.Output.Should().Contain("Deleted the dataset ds_1.");
        deployment.Routes.Where(route => route.StartsWith("DELETE", StringComparison.Ordinal)).Should().HaveCount(3);
    }

    [Fact]
    public async Task Dataset_update__sends_the_entity_tag_it_read__and_refuses_a_change_of_nothing()
    {
        using var deployment = Deployment()
            .Json("GET /rag/v1/datasets/ds_1", """{"id":"ds_1","name":"Handbook"}""", entityTag: "\"v7\"")
            .Json("PATCH /rag/v1/datasets/ds_1", """{"id":"ds_1","name":"Policies"}""");
        using var cli = await deployment.SignedInAsync();

        var updated = await cli.RunAsync("dataset update Handbook --name Policies --description Rules");
        var nothing = await cli.RunAsync("dataset update Handbook");

        updated.Output.Should().Contain("Updated the dataset Policies.");
        var patch = deployment.Requests.Single(request => request.Method == "PATCH");
        patch.IfMatch.Should().Be("\"v7\"");
        patch.Body.Should().Be("""{"name":"Policies","description":"Rules"}""");
        nothing.ExitCode.Should().Be(2);
        nothing.Error.Should().Contain("Give --name or --description.");
    }

    [Fact]
    public async Task Dataset_and_document_tables__show_the_counts__and_a_long_chunk_is_shortened()
    {
        using var deployment = Deployment()
            .Json("GET /rag/v1/datasets/ds_1/documents", """{"items":[{"id":"doc_1","name":"leave.txt","status":"succeeded","sizeBytes":1234,"stats":{"chunks":2}}]}""")
            .Json("GET /rag/v1/datasets/ds_1/documents/doc_1", """{"id":"doc_1","name":"leave.txt","status":"running","stats":{"chunks":0}}""")
            .Json($"GET {Chunks}", $$"""{"items":[{"ordinal":0,"tokenCount":40,"text":"{{_longText}}"},{"ordinal":1,"tokenCount":2,"text":"Short."}]}""")
            .Json("GET /rag/v1/datasets/ds_1/stats", """{"documents":1,"chunks":2,"tokens":42,"bytes":1234}""");
        using var cli = await deployment.SignedInAsync();

        var datasets = await cli.RunAsync("dataset list");
        var documents = await cli.RunAsync("document list Handbook --status succeeded");
        var status = await cli.RunAsync("document status Handbook doc_1");
        var chunks = await cli.RunAsync("chunk list Handbook doc_1 --search leave --limit 10");
        var stats = await cli.RunAsync("dataset stats Handbook");

        datasets.Output.Should().Contain("Handbook").And.Contain("e@main@openai");
        documents.Output.Should().Contain("leave.txt").And.Contain("1234");
        deployment.Requests.Single(request => request.Path == "/rag/v1/datasets/ds_1/documents").Query.Should().Be("?limit=200&status=succeeded");
        status.Output.Should().Contain("leave.txt: running, 0 chunks.");
        chunks.Output.Should().Contain(_longText[..80] + "…").And.Contain("Short.");
        deployment.Requests.Single(request => request.Path == Chunks).Query.Should().Be("?limit=10&search=leave");
        stats.Output.Should().Contain("1 documents, 2 chunks, 42 tokens, 1234 bytes.");
    }

    [Fact]
    public async Task Document_upload__refuses_a_missing_file__and_wait_ends_with_exit_one_when_a_document_failed()
    {
        var file = Path.Combine(_folder.FullName, "leave.txt");
        await File.WriteAllTextAsync(file, "Annual leave is 25 days.", TestContext.Current.CancellationToken);
        using var deployment = Deployment()
            .Json("POST /rag/v1/datasets/ds_1/documents", """[{"id":"doc_1","name":"leave.txt","status":"queued"}]""")
            .Json("GET /rag/v1/datasets/ds_1/documents/doc_1", """{"id":"doc_1","name":"leave.txt","status":"failed","stats":{"chunks":0}}""");
        using var cli = await deployment.SignedInAsync();

        var missing = await cli.RunAsync($"document upload Handbook {Path.Combine(_folder.FullName, "absent.txt")}");
        var parsed = await cli.RunAsync($"document upload Handbook {file} --parse");
        var waited = await cli.RunAsync($"document upload Handbook {file} --wait");

        missing.ExitCode.Should().Be(2);
        missing.Error.Should().Contain("There is no file");
        parsed.ExitCode.Should().Be(0, parsed.Error);
        parsed.Output.Should().Contain("doc_1").And.Contain("queued");
        deployment.Requests.Where(request => request.Method == "POST").Select(request => request.Query).Should().Equal("?autoParse=true", "?autoParse=true");
        waited.ExitCode.Should().Be(1);
        waited.Error.Should().Contain("leave.txt: failed");
        waited.Output.Should().Contain("failed");
    }

    [Fact]
    public async Task Document_parse_and_cancel__send_the_documents_named()
    {
        using var deployment = Deployment()
            .Json("POST /rag/v1/datasets/ds_1/documents:parse", """{"queued":2}""")
            .Json("POST /rag/v1/datasets/ds_1/documents:cancel", """{"cancelled":1}""");
        using var cli = await deployment.SignedInAsync();

        var parsed = await cli.RunAsync("document parse Handbook doc_1 doc_2");
        var cancelled = await cli.RunAsync("document cancel Handbook doc_1");

        parsed.Output.Should().Contain("Queued: doc_1, doc_2.");
        cancelled.Output.Should().Contain("Asked to cancel: doc_1.");
        deployment.Requests.First(request => request.Path.EndsWith(":parse", StringComparison.Ordinal)).Body.Should().Be("""{"documentIds":["doc_1","doc_2"]}""");
    }

    [Fact]
    public async Task A_refusal__becomes_its_detail_and_code__and_one_that_is_not_a_problem_document_its_status()
    {
        var target = Path.Combine(_folder.FullName, "out.txt");
        using var deployment = Deployment()
            .Problem("GET /rag/v1/datasets/ds_1/documents/doc_1/content", HttpStatusCode.NotFound, "document.not_found", "The document has no file.")
            .Text("GET /rag/v1/datasets/ds_1/documents/doc_2/content", "<html>Gone</html>", HttpStatusCode.Gone, "text/html")
            .Text("GET /rag/v1/datasets/ds_1/stats", "not json", HttpStatusCode.Unauthorized);
        using var cli = await deployment.SignedInAsync();

        var problem = await cli.RunAsync($"document download Handbook doc_1 --out {target}");
        var html = await cli.RunAsync($"document download Handbook doc_2 --out {target}");
        var expired = await cli.RunAsync("dataset stats Handbook");

        problem.ExitCode.Should().Be(1);
        problem.Error.Should().Contain("The document has no file. (document.not_found)");
        html.ExitCode.Should().Be(1);
        html.Error.Should().Contain("The request failed with 410.");
        expired.ExitCode.Should().Be(3);
        expired.Error.Should().Contain("The request failed with 401.").And.Contain("Sign in again: prism-rag auth login");
        File.Exists(target).Should().BeFalse("nothing is written for a refusal");
    }

    [Fact]
    public async Task Retrieve__as_a_table_shortens_long_chunks_and_tells_the_trace__and_says_when_nothing_passed()
    {
        using var deployment = Deployment()
            .Json("POST /rag/v1/retrieval", $$$"""
                {"chunks":[{"relevance":0.9,"keywordSimilarity":0.5,"semanticSimilarity":null,"documentName":"leave.txt","pages":[1,2],"text":"{{{_longText}}}"}],
                 "trace":{"query":"leave","steps":[{"order":1,"id":"keyword","durationMs":1.5,"candidates":10,"notes":["fast"]},{"order":2,"id":"rerank","durationMs":2,"candidates":4,"notes":[]}]}}
                """);
        using var cli = await deployment.SignedInAsync();

        var found = await cli.RunAsync("retrieve leave --dataset Handbook --document doc_1 --document doc_2 --candidates 16 --offset 8 --trace");
        deployment.Json("POST /rag/v1/retrieval", """{"chunks":[]}""");
        var none = await cli.RunAsync("retrieve leave --dataset Handbook --trace");

        found.ExitCode.Should().Be(0, found.Error);
        found.Output.Should().Contain("0.900").And.Contain("0.500").And.Contain("1, 2").And.Contain(_longText[..80] + "…");
        found.Error.Should().Contain("Query: leave").And.Contain("1 keyword: 1.500 ms, 10 candidates. fast").And.Contain("2 rerank: 2.000 ms, 4 candidates");
        using (var sent = JsonDocument.Parse(deployment.Requests.First(request => request.Path == "/rag/v1/retrieval").Body))
        {
            sent.RootElement.GetProperty("documents").GetArrayLength().Should().Be(2);
            sent.RootElement.GetProperty("offset").GetInt32().Should().Be(8);
            sent.RootElement.GetProperty("settings").GetProperty("rerankCandidates").GetInt32().Should().Be(16);
        }

        none.ExitCode.Should().Be(0);
        none.Error.Should().Contain("Nothing passed the threshold.").And.NotContain("Query:");
    }

    [Fact]
    public async Task A_dataset_is_named_by_its_id_or_name__and_an_unknown_one_says_where_to_look()
    {
        using var deployment = Deployment().Json("GET /rag/v1/datasets/ds_1", """{"id":"ds_1","name":"Handbook","embeddingModel":"e@main@openai","templates":["builtin/general@sha256:abc"],"stats":{"documents":1,"chunks":2}}""");
        using var cli = await deployment.SignedInAsync();

        var byId = await cli.RunAsync("dataset get ds_1");
        var unknown = await cli.RunAsync("dataset get Nothing");

        byId.Output.Should().Contain("Handbook (ds_1)").And.Contain("templates        builtin/general@sha256:abc");
        unknown.ExitCode.Should().Be(1);
        unknown.Error.Should().Contain("There is no dataset 'Nothing' in the current workspace; see prism-rag dataset list.");
    }
}
