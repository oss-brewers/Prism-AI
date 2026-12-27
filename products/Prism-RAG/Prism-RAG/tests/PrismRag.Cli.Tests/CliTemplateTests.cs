using System.IO.Compression;
using System.Net.Http.Json;
using System.Text.Json;
using PrismRag.Abstractions.Models;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Cli.Tests;

/// <summary>
/// The template and skill commands (C4.9), and the milestone <i>Templated</i>: a skill and two templates written as files
/// are pushed, validated, tested on a sample and published from the command line, a dataset takes the ingestion template,
/// and an upload ingests with the extraction it names.
/// </summary>
[Trait("Category", "Component")]
[Collection(CliDatabaseCollection.Name)]
public sealed class CliTemplateTests(PostgresFixture server)
{
    private const string Email = "template-author@example.com";

    private const string Skill = """
        ---
        name: effective-date
        description: Finds the date a policy takes effect.
        ---
        Find the date the policy takes effect, written as the text writes it.
        """;

    private const string Extraction = """
        template: prism.rag/1.0
        kind: extraction
        description: The date a policy takes effect.
        scope: document
        skill: effective-date
        output:
          target: metadata
          schema:
            type: object
            properties:
              effective: { type: string, description: "When the policy takes effect" }
        """;

    private const string Ingestion = """
        template: prism.rag/1.0
        kind: ingestion
        extends: builtin/general@1
        description: The handbook's documents, with the date each takes effect.
        stages:
          extract: [handbook-dates]
        """;

    private const string Sample = "Annual leave is twenty-five days.\n\nThis policy takes effect on 1 January 2027.";

    private static JsonElement Json(CliResult result)
    {
        result.ExitCode.Should().Be(0, result.Error + result.Output);
        using var document = JsonDocument.Parse(result.Output);
        return document.RootElement.Clone();
    }

    [Fact]
    public async Task Files_in_a_folder__are_pushed_validated_tested_published_and_pinned__and_an_upload_ingests_with_them()
    {
        var script = new ScriptedCompletions { ScriptRetrieval = false };
        script.Features.Add(ModelFeatures.Extract("handbook-dates"));
        await using var host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
            {
                ["Prism:Rag:Host:Roles"] = "ingestion",
                ["Prism:Rag:Jobs:Queues:ingestion:Concurrency"] = "1",
                ["Prism:Rag:Plugins:Load:Enabled:1"] = "parsing.text",
                ["Prism:Rag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                ["Prism:Rag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                ["Prism:Rag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
            },
            Plugins = [.. ScriptedCompletions.Plugins, typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly, typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly],
            Configure = script.Configure,
        }, TestContext.Current.CancellationToken);
        using var cli = new CliRunner(host.CreateHandler);
        var user = host.Identities.Register(Email, platformAdmin: true);
        (await cli.RunAsync($"auth login --server {host.Address.ToString().TrimEnd('/')} --token-stdin", host.Identities.Token(user))).ExitCode.Should().Be(0);

        var folder = Directory.CreateTempSubdirectory("prismrag-cli-templates-");
        try
        {
            var skillFolder = Directory.CreateDirectory(Path.Combine(folder.FullName, "effective-date"));
            await File.WriteAllTextAsync(Path.Combine(skillFolder.FullName, "SKILL.md"), Skill, TestContext.Current.CancellationToken);
            var extraction = Path.Combine(folder.FullName, "handbook-dates.yaml");
            await File.WriteAllTextAsync(extraction, Extraction, TestContext.Current.CancellationToken);
            var ingestion = Path.Combine(folder.FullName, "handbook.yaml");
            await File.WriteAllTextAsync(ingestion, Ingestion, TestContext.Current.CancellationToken);
            var sample = Path.Combine(folder.FullName, "leave.txt");
            await File.WriteAllTextAsync(sample, Sample, TestContext.Current.CancellationToken);

            // The skill, then the extraction: validated, tested on the sample, published.
            Json(await cli.RunAsync($"skill push {skillFolder.FullName} -o json")).GetProperty("created").GetBoolean().Should().BeTrue();
            (await cli.RunAsync("skill list")).Output.Should().Contain("effective-date");
            (await cli.RunAsync($"template validate {extraction}")).ExitCode.Should().Be(0);
            script.Chats.Enqueue(new ScriptedChatClient().Reply("""{"effective":"1 January 2027"}"""));
            var tested = Json(await cli.RunAsync($"template test {extraction} --sample {sample} --include items -o json"));
            var extract = tested.GetProperty("stages").EnumerateArray().Single(stage => stage.GetProperty("stage").GetString() == "extract");
            extract.GetProperty("result").GetProperty("items")[0].GetProperty("value").GetProperty("effective").GetString().Should().Be("1 January 2027");
            Json(await cli.RunAsync($"template publish {extraction} -o json")).GetProperty("version").GetInt32().Should().Be(1);

            // The ingestion template that names it, tested up to its chunks and published.
            (await cli.RunAsync($"template validate {ingestion}")).ExitCode.Should().Be(0);
            var chunked = Json(await cli.RunAsync($"template test {ingestion} --sample {sample} --stop-after chunk --include chunks -o json"));
            chunked.GetProperty("stages").EnumerateArray().Select(stage => stage.GetProperty("stage").GetString()).Should().Equal("begin", "parse", "chunk");
            Json(await cli.RunAsync($"template publish {ingestion} -o json")).GetProperty("version").GetInt32().Should().Be(1);
            (await cli.RunAsync("template list --kind ingestion")).Output.Should().Contain("handbook").And.Contain("builtin/general");

            // A dataset takes it, and an upload ingests with the extraction.
            var datasetId = Json(await cli.RunAsync("dataset create --name Handbook -o json")).GetProperty("id").GetString()!;
            using var client = PrismRag.Client.PrismRagClient.Create(new PrismRag.Client.PrismRagClientOptions { BaseAddress = host.Address, Transport = host.Identities.Handler(user, host.CreateHandler()), MaxRetries = 0 });
            client.Workspace = user.PersonalTenant;

            // The dataset declares the metadata field the extraction fills, which retrieval filters on.
            using (var read = await client.Http.GetAsync(new Uri($"api/v1/datasets/{datasetId}", UriKind.Relative), TestContext.Current.CancellationToken))
            using (var patch = new HttpRequestMessage(HttpMethod.Patch, new Uri($"api/v1/datasets/{datasetId}", UriKind.Relative)) { Content = JsonContent.Create(new { enrichment = new { metadataFields = new[] { new { name = "effective", type = "text" } } } }) })
            {
                patch.Headers.IfMatch.Add(read.Headers.ETag!);
                using var declared = await client.Http.SendAsync(patch, TestContext.Current.CancellationToken);
                declared.IsSuccessStatusCode.Should().BeTrue(await declared.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
            }

            Json(await cli.RunAsync("dataset templates set Handbook handbook@1 -o json")).GetProperty("pins").GetArrayLength().Should().Be(1);
            (await cli.RunAsync("dataset templates show Handbook")).Output.Should().Contain("handbook");
            script.Chats.Enqueue(new ScriptedChatClient().Reply("""{"effective":"1 January 2027"}"""));
            var upload = await cli.RunAsync($"document upload Handbook {sample} --wait --timeout 00:01:30 -o json");
            Json(upload).EnumerateArray().Single().GetProperty("status").GetString().Should().Be("succeeded", upload.Error);
            script.Chats.Should().BeEmpty("the ingestion's extract stage asked the model");

            // The extracted metadata is found by a retrieval's metadata filter (C5.1).
            {
                object Filter(string value) => new
                {
                    question = "annual leave",
                    datasets = new[] { datasetId },
                    settings = new { similarityThreshold = 0.0, metadataFilter = new { mode = "manual", conditions = new[] { new { key = "effective", @operator = "=", value } } } },
                };
                using var matching = await client.Http.PostAsJsonAsync(new Uri("api/v1/retrieval", UriKind.Relative), Filter("1 January 2027"), TestContext.Current.CancellationToken);
                using var other = await client.Http.PostAsJsonAsync(new Uri("api/v1/retrieval", UriKind.Relative), Filter("1 January 2030"), TestContext.Current.CancellationToken);
                var found = JsonElement.Parse(await matching.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
                var missed = JsonElement.Parse(await other.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
                matching.IsSuccessStatusCode.Should().BeTrue(found.ToString());
                found.GetProperty("chunks").GetArrayLength().Should().BePositive(found.ToString());
                missed.GetProperty("chunks").GetArrayLength().Should().Be(0, missed.ToString());
            }
            Json(await cli.RunAsync("dataset reapply Handbook --dry-run -o json")).GetProperty("changed").GetArrayLength().Should().Be(0);
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Export_import_diff_retire__and_skill_show_and_pull()
    {
        await using var host = await ApiTestHost.StartAsync(server, cancellationToken: TestContext.Current.CancellationToken);
        using var cli = new CliRunner(host.CreateHandler);
        var user = host.Identities.Register("sharer@example.com", platformAdmin: true);
        (await cli.RunAsync($"auth login --server {host.Address.ToString().TrimEnd('/')} --token-stdin", host.Identities.Token(user))).ExitCode.Should().Be(0);
        var folder = Directory.CreateTempSubdirectory("prismrag-cli-share-");
        try
        {
            var file = Path.Combine(folder.FullName, "answers.yaml");
            await File.WriteAllTextAsync(file, "template: prism.rag/1.0\nkind: retrieval\nstrategy: hybrid\nsettings: { topK: 4 }\n", TestContext.Current.CancellationToken);
            Json(await cli.RunAsync($"template publish {file} -o json")).GetProperty("version").GetInt32().Should().Be(1);
            await File.WriteAllTextAsync(file, "template: prism.rag/1.0\nkind: retrieval\nstrategy: hybrid\nsettings: { topK: 6 }\n", TestContext.Current.CancellationToken);
            Json(await cli.RunAsync($"template publish {file} -o json")).GetProperty("version").GetInt32().Should().Be(2);

            var diff = await cli.RunAsync("template diff retrieval answers 1 2");
            diff.Error.Should().Contain("- ").And.Contain("+ ").And.Contain("topK");

            var archive = Path.Combine(folder.FullName, "answers.zip");
            (await cli.RunAsync($"template export retrieval/answers@2 --out {archive}")).ExitCode.Should().Be(0);
            using (var zip = await ZipFile.OpenReadAsync(archive, TestContext.Current.CancellationToken))
            {
                zip.Entries.Select(entry => entry.FullName).Should().Contain("manifest.json");
            }

            var imported = Json(await cli.RunAsync($"template import {archive} -o json"));
            imported.GetProperty("templates")[0].GetProperty("outcome").GetString().Should().Be("existed", "the tenant has that version");
            (await cli.RunAsync("template retire retrieval answers 1")).ExitCode.Should().Be(0);

            var shown = Json(await cli.RunAsync("skill show builtin/claims -o json"));
            shown.GetProperty("files").EnumerateArray().Should().Contain(entry => entry.GetProperty("path").GetString() == "SKILL.md");
            var pulled = Path.Combine(folder.FullName, "claims");
            (await cli.RunAsync($"skill pull builtin/claims --out {pulled}")).ExitCode.Should().Be(0);
            File.Exists(Path.Combine(pulled, "SKILL.md")).Should().BeTrue();
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
