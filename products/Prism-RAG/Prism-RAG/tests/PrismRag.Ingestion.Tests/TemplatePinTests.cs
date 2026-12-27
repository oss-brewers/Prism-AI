using System.Net;
using System.Text;
using System.Text.Json;
using PrismRag.Client;

namespace PrismRag.Ingestion.Tests;

/// <summary>
/// A dataset ingests through its pinned ingestion templates (C4.4, <c>ReapplyTests</c>): pinning a template changes the
/// configuration of the documents it takes, a dry run of reapply counts exactly those, reapplying ingests them with the
/// template, and the pins are checked.
/// </summary>
[Trait("Category", "Component")]
public sealed class TemplatePinTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Pinning_a_template__changes_the_configuration__reapply_counts_and_then_ingests_with_it()
    {
        await using var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true);
        using var owner = await host.OwnerAsync();
        var text = string.Join("\n\n", Enumerable.Range(1, 60).Select(index => $"Paragraph {index} says something about the subject at some length, so that it is worth a chunk of its own."));
        var ids = await host.UploadFilesAsync(owner, [("long.txt", Encoding.UTF8.GetBytes(text))]);
        (await host.SettledAsync(owner)).Values.Should().OnlyContain(document => document.GetProperty("status").GetString() == "succeeded");
        var before = await ChunksAsync(owner, host.Dataset, ids["long.txt"]);

        var (unpinned, nothing) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{host.Dataset}/documents:reapply", new { dryRun = true });
        await PublishAsync(owner, "whole-documents", new { template = "prism.rag/1.0", kind = "ingestion", extends = "builtin/general@1", stages = new { chunk = new { chunker = "one" } } });
        var (pinned, pins) = await IngestionApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/datasets/{host.Dataset}/templates", new { templates = new[] { "whole-documents" } });
        var (_, dry) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{host.Dataset}/documents:reapply", new { dryRun = true });
        var (reapplied, runs) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{host.Dataset}/documents:reapply", new { });
        (await host.SettledAsync(owner)).Values.Should().OnlyContain(document => document.GetProperty("status").GetString() == "succeeded");
        var after = await ChunksAsync(owner, host.Dataset, ids["long.txt"]);
        var (_, settled) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{host.Dataset}/documents:reapply", new { dryRun = true });

        unpinned.Should().Be(HttpStatusCode.OK, nothing.ToString());
        nothing.GetProperty("changed").GetArrayLength().Should().Be(0, "nothing changed yet");
        pinned.Should().Be(HttpStatusCode.OK, pins.ToString());
        pins.GetProperty("affectedDocuments").GetInt32().Should().Be(1);
        pins.GetProperty("pins")[0].GetProperty("name").GetString().Should().Be("whole-documents");
        pins.GetProperty("pins")[0].GetProperty("identity").GetString().Should().StartWith("sha256:");
        dry.GetProperty("changed").EnumerateArray().Select(id => id.GetString()).Should().Equal(ids["long.txt"]);
        dry.GetProperty("runs").GetArrayLength().Should().Be(0, "a dry run starts nothing");
        reapplied.Should().Be(HttpStatusCode.OK, runs.ToString());
        runs.GetProperty("runs").GetArrayLength().Should().Be(1);
        before.Should().BeGreaterThan(1);
        after.Should().Be(1, "the pinned template keeps each document whole");
        settled.GetProperty("changed").GetArrayLength().Should().Be(0, "the document was ingested with the pinned template");
    }

    [Fact]
    public async Task Pinning_back_the_built_in_template_of_the_dataset_s_mode__changes_no_document()
    {
        await using var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true);
        using var owner = await host.OwnerAsync();
        await host.UploadFilesAsync(owner, [("a.txt", Encoding.UTF8.GetBytes("Alpha.\n\nBeta.")), ("b.txt", Encoding.UTF8.GetBytes("Gamma."))]);
        await host.SettledAsync(owner);

        var (status, pins) = await IngestionApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/datasets/{host.Dataset}/templates", new { templates = new[] { "builtin/general@1" } });
        var (_, dry) = await IngestionApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{host.Dataset}/documents:reapply", new { dryRun = true });

        status.Should().Be(HttpStatusCode.OK, pins.ToString());
        pins.GetProperty("affectedDocuments").GetInt32().Should().Be(0, "the built-in template is the general mode's defaults");
        dry.GetProperty("changed").GetArrayLength().Should().Be(0, "their configuration hash did not change, so nothing is ingested again");
        dry.GetProperty("unchanged").GetInt32().Should().Be(2);
    }

    [Fact]
    public async Task Pins__are_checked()
    {
        // The chunkers are loaded, as publication checks that each plugin a template names is.
        await using var host = await IngestionApiHost.StartAsync(realPipeline: true);
        using var owner = await host.OwnerAsync();
        await PublishAsync(owner, "pdfs-only", new
        {
            template = "prism.rag/1.0",
            kind = "ingestion",
            extends = "builtin/general@1",
            match = new { mediaTypes = new[] { "application/pdf" } },
        });

        var (lastMatches, problem) = await IngestionApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/datasets/{host.Dataset}/templates", new { templates = new[] { "builtin/general@1", "pdfs-only" } });
        var (unknown, missing) = await IngestionApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/datasets/{host.Dataset}/templates", new { templates = new[] { "no-such-template" } });
        var (ordered, pins) = await IngestionApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/datasets/{host.Dataset}/templates", new { templates = new[] { "pdfs-only", "builtin/general@1" } });
        var (_, read) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{host.Dataset}/templates");

        lastMatches.Should().Be(HttpStatusCode.UnprocessableEntity);
        problem.GetProperty("code").GetString().Should().Be("template.invalid");
        unknown.Should().Be(HttpStatusCode.UnprocessableEntity, missing.ToString());
        ordered.Should().Be(HttpStatusCode.OK, pins.ToString());
        read.GetProperty("pins").EnumerateArray().Select(pin => pin.GetProperty("name").GetString()).Should().Equal("pdfs-only", "builtin/general");
        read.GetProperty("pins")[0].GetProperty("match").GetProperty("mediaTypes")[0].GetString().Should().Be("application/pdf");
    }

    private static async Task PublishAsync(PrismRagClient client, string name, object document)
    {
        var (saved, draft) = await IngestionApiHost.SendAsync(client, HttpMethod.Put, $"api/v1/templates/ingestion/{name}/draft", new { baseHash = (string?)null, document });
        saved.Should().Be(HttpStatusCode.OK, draft.ToString());
        var (published, version) = await IngestionApiHost.SendAsync(client, HttpMethod.Post, $"api/v1/templates/ingestion/{name}:publish", new { draftHash = draft.GetProperty("draftHash").GetString() });
        published.Should().Be(HttpStatusCode.OK, version.ToString());
    }

    private static async Task<int> ChunksAsync(PrismRagClient client, string dataset, string document)
    {
        var (status, body) = await IngestionApiHost.SendAsync(client, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents/{document}/chunks?limit=100");
        status.Should().Be(HttpStatusCode.OK, body.ToString());
        return (body.ValueKind == JsonValueKind.Array ? body : body.GetProperty("items")).GetArrayLength();
    }
}
