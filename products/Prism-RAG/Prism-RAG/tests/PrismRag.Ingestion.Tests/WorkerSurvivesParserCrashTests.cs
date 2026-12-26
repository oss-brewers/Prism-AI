using System.Net;
using System.Text;
using PrismRag.Testing.Parsing;

namespace PrismRag.Ingestion.Tests;

/// <summary>
/// Exit criterion 4 of Phase 5 (FR-PARSE-040): a document whose parser crashes the parser host fails alone, as permanent
/// after the second crash, while the worker carries on and ingests the documents beside it.
/// </summary>
[Trait("Category", "Integration")]
public sealed class WorkerSurvivesParserCrashTests
{
    [Fact]
    public async Task A_document_that_crashes_the_parser_host__fails_alone__and_the_same_worker_ingests_the_others()
    {
        using var fixture = FaultyParserInstallation.Install();
        var settings = new Dictionary<string, string?>(fixture.Settings(enabledIndex: 7))
        {
            ["Prism:Rag:Jobs:Retry:BaseDelay"] = "00:00:00.200",
            ["Prism:Rag:ParserHost:PoolSize"] = "1",

            // A process that does not even manage to exit under load is killed, as one that crashed would be.
            ["Prism:Rag:ParserHost:TimeLimit"] = "00:00:20",
        };
        await using var host = await IngestionApiHost.StartAsync(runsJobs: true, realPipeline: true, extra: settings);
        using var owner = await host.OwnerAsync();

        // The faulty parser reads .eml, a type the upload accepts and no parser of this host reads. When an e-mail parser
        // arrives (WP-5.4), it must not be enabled here, or the fixture must take another type.
        var uploaded = await host.UploadFilesAsync(owner,
        [
            ("crash.eml", Encoding.UTF8.GetBytes("crash\nNever read.")),
            ("good.eml", Encoding.UTF8.GetBytes("ok\nThe quokka smiles at visitors on Rottnest Island.")),
            ("notes.txt", Encoding.UTF8.GetBytes("The lighthouse keeper writes his log every evening.")),
        ]);
        var settled = await host.SettledAsync(owner, TimeSpan.FromMinutes(3));
        var (status, failed) = await IngestionApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{host.Dataset}/ingestion-runs?status=failed");

        settled[uploaded["crash.eml"]].GetProperty("status").GetString().Should().Be("failed");
        settled[uploaded["good.eml"]].GetProperty("status").GetString().Should().Be("succeeded", "the parser host process that crashed was replaced");
        settled[uploaded["notes.txt"]].GetProperty("status").GetString().Should().Be("succeeded");
        (await host.RecordsAsync(uploaded["good.eml"])).Should().NotBeEmpty();
        status.Should().Be(HttpStatusCode.OK);
        var run = failed.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        run.GetProperty("documentId").GetString().Should().Be(uploaded["crash.eml"]);
        run.GetProperty("error").GetString().Should().Contain("failed on it twice");
        run.GetProperty("attempt").GetInt32().Should().Be(2, "the first crash may pass and is tried again; the second is final");
    }
}
