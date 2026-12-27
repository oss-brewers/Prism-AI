using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Models;
using PrismRag.Abstractions.Storage;
using PrismRag.Client;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Models;

namespace PrismRag.Templates.Tests;

/// <summary>A host whose extraction of claims answers from a script.</summary>
public sealed class TrialHost : IAsyncLifetime
{
    private readonly PostgresFixture _server = new();

    public ScriptedCompletions Script { get; } = new() { ScriptRetrieval = false };

    public ApiTestHost Host { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        Script.Features.Add(ModelFeatures.Extract("builtin/claims"));
        Script.Features.Add(ModelFeatures.Extract("builtin/timeline-events"));
        await _server.InitializeAsync();
        Host = await ApiTestHost.StartAsync(_server, new ApiTestHostOptions
        {
            Plugins = [.. ScriptedCompletions.Plugins, typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly, typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly, typeof(PrismRag.Plugins.Compilation.CompilationPlugin).Assembly, typeof(PrismRag.Plugins.Functions.FunctionsPlugin).Assembly],
            Settings = new Dictionary<string, string?>(ScriptedCompletions.Settings)
            {
                ["Prism:Rag:Plugins:Load:Enabled:1"] = "parsing.text",
                ["Prism:Rag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                ["Prism:Rag:Plugins:Load:Enabled:3"] = "compilation.builtin",
                ["Prism:Rag:Plugins:Load:Enabled:4"] = "functions.builtin",
            },
            Configure = Script.Configure,
        }, TestContext.Current.CancellationToken);
    }

    public async ValueTask DisposeAsync()
    {
        await Host.DisposeAsync();
        await _server.DisposeAsync();
    }

    public PrismRagClient NewTenant(out string tenant)
    {
        var user = Host.Identities.Register($"tester-{IdFactory.System.NewGuid():N}@example.com");
        tenant = user.PersonalTenant;
        var client = PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.Identities.Handler(user, Host.CreateHandler()), MaxRetries = 0 });
        client.Workspace = tenant;
        return client;
    }
}

/// <summary>
/// Testing a template (C4.9; L04, section 8): an extraction template runs on a text's passages, an ingestion template
/// runs its stages on a sample with the Indexer a sink, and nothing reaches a dataset or stays behind.
/// </summary>
[Trait("Category", "Component")]
public sealed class TemplateTestRunTests(TrialHost fixture) : IClassFixture<TrialHost>
{
    private const string Passage = "The plant opened in March 2021 after two years of building.";

    [Fact]
    public async Task An_extraction_template__is_tested_on_a_text__with_its_items__and_its_prompts_for_an_editor()
    {
        using var owner = fixture.NewTenant(out _);
        fixture.Script.Chats.Enqueue(new ScriptedChatClient().Reply("""{"claims":[{"statement":"The plant opened in 2021.","quote":"The plant opened in March 2021","chunk":"p1"}]}"""));

        var (status, answer) = await Templates.SendAsync(owner, HttpMethod.Post, "api/v1/templates:test", new
        {
            template = new { reference = "builtin/claims@1", kind = "extraction" },
            sample = new { text = Passage },
            include = new[] { "chunks", "items", "prompts" },
        });

        status.Should().Be(HttpStatusCode.OK, answer.ToString());
        var stages = answer.GetProperty("stages").EnumerateArray().ToList();
        stages.Select(stage => stage.GetProperty("stage").GetString()).Should().Equal("chunk", "extract");
        stages[0].GetProperty("counters").GetProperty("chunks").GetInt64().Should().Be(1);
        var extract = stages[1];
        extract.GetProperty("status").GetString().Should().Be("succeeded", extract.ToString());
        var item = extract.GetProperty("result").GetProperty("items").EnumerateArray().Single();
        item.GetProperty("value").GetProperty("statement").GetString().Should().Be("The plant opened in 2021.");
        item.GetProperty("sources").EnumerateArray().Select(source => source.GetString()).Should().Equal("p1");
        extract.GetProperty("result").GetProperty("prompts").EnumerateArray().Single().GetString().Should().Contain(Passage);
        answer.GetProperty("identity").GetString().Should().StartWith("sha256:");
    }

    [Fact]
    public async Task An_ingestion_template__runs_its_stages_on_a_sample__and_leaves_nothing_behind()
    {
        using var owner = fixture.NewTenant(out var tenant);

        var (status, answer) = await Templates.SendAsync(owner, HttpMethod.Post, "api/v1/templates:test", new
        {
            template = new { reference = "builtin/general@1", kind = "ingestion" },
            sample = new { text = "First paragraph of the sample.\n\nSecond paragraph of the sample.", fileName = "sample.txt", mediaType = "text/plain" },
            include = new[] { "chunks" },
        });

        status.Should().Be(HttpStatusCode.OK, answer.ToString());
        var stages = answer.GetProperty("stages").EnumerateArray().ToList();
        stages.Select(stage => stage.GetProperty("stage").GetString()).Should().StartWith(["begin", "parse", "chunk"], answer.ToString());
        stages.Should().OnlyContain(stage => stage.GetProperty("status").GetString() == "succeeded", answer.ToString());
        var chunked = stages.Single(stage => stage.GetProperty("stage").GetString() == "chunk");
        chunked.GetProperty("result").GetProperty("chunks").EnumerateArray().Should().NotBeEmpty();
        chunked.GetProperty("result").GetProperty("chunks")[0].GetProperty("text").GetString().Should().Contain("paragraph of the sample");

        var blobs = fixture.Host.App.Services.GetRequiredService<IBlobStore>();
        var left = new List<string>();
        await foreach (var blob in blobs.ListAsync(BlobPrefix.Temporary(WorkspaceId.Parse(tenant)), Templates.Cancellation))
        {
            left.Add(blob.Key.ToString());
        }

        left.Should().NotContain(key => key.Contains("pipeline-test-", StringComparison.Ordinal), "a test removes its blobs");
        var (_, datasets) = await Templates.SendAsync(owner, HttpMethod.Get, "api/v1/datasets");
        datasets.GetProperty("items").EnumerateArray().Should().BeEmpty("a test makes no dataset");
    }

    [Fact]
    public async Task A_retrieval_template__is_tested_with_a_question__through_its_strategy__with_the_trace()
    {
        using var owner = fixture.NewTenant(out _);
        var (_, dataset) = await Templates.SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = "Handbook" });

        var (status, answer) = await Templates.SendAsync(owner, HttpMethod.Post, "api/v1/templates:test", new
        {
            template = new { document = new { template = "prism.rag/1.0", kind = "retrieval", strategy = "hybrid", settings = new { topN = 3 } } },
            sample = new { text = "How long is annual leave?" },
            datasets = new[] { dataset.GetProperty("id").GetString() },
            include = new[] { "chunks", "trace" },
        });

        status.Should().Be(HttpStatusCode.OK, answer.ToString());
        var stage = answer.GetProperty("stages").EnumerateArray().Single();
        (stage.GetProperty("stage").GetString(), stage.GetProperty("status").GetString()).Should().Be(("retrieve", "succeeded"), stage.ToString());
        stage.GetProperty("result").GetProperty("trace").GetProperty("steps").GetArrayLength().Should().BePositive();
    }

    [Fact]
    public async Task A_compilation_template__runs_its_document_scope_compilers_on_the_sample__and_skips_the_dataset_ones()
    {
        using var owner = fixture.NewTenant(out _);
        fixture.Script.Chats.Enqueue(new ScriptedChatClient().Reply("""{"events":[{"date":"12 March 2021","title":"The plant opened."}]}"""));

        var (status, answer) = await Templates.SendAsync(owner, HttpMethod.Post, "api/v1/templates:test", new
        {
            template = new
            {
                document = new
                {
                    template = "prism.rag/1.0",
                    kind = "compilation",
                    compilers = new object[] { new { compiler = "compilation.timeline", scope = "document" }, new { compiler = "compilation.graph", scope = "dataset" } },
                },
            },
            sample = new { text = "The plant opened on 12 March 2021." },
            include = new[] { "items" },
        });

        status.Should().Be(HttpStatusCode.OK, answer.ToString());
        var stages = answer.GetProperty("stages").EnumerateArray().ToList();
        stages.Select(stage => (stage.GetProperty("stage").GetString(), stage.GetProperty("status").GetString())).Should().Equal([("compilation.timeline", "succeeded"), ("compilation.graph", "skipped")], answer.ToString());
        stages[0].GetProperty("result").GetProperty("artifacts")[0].GetProperty("fields").GetProperty("date").GetString().Should().Be("2021-03-12");
    }

    [Fact]
    public async Task Stopping_after_a_stage__runs_no_later_one()
    {
        using var owner = fixture.NewTenant(out _);

        var (status, answer) = await Templates.SendAsync(owner, HttpMethod.Post, "api/v1/templates:test", new
        {
            template = new { reference = "builtin/general@1", kind = "ingestion" },
            sample = new { text = "One paragraph." },
            stopAfter = "parse",
        });

        status.Should().Be(HttpStatusCode.OK, answer.ToString());
        answer.GetProperty("stages").EnumerateArray().Select(stage => stage.GetProperty("stage").GetString()).Should().Equal("begin", "parse");
    }

    [Fact]
    public async Task An_unknown_result__a_stored_document_as_sample__and_too_many_tests__are_refused()
    {
        using var owner = fixture.NewTenant(out _);
        var target = new { reference = "builtin/general@1", kind = "ingestion" };

        var (unknown, unknownProblem) = await Templates.SendAsync(owner, HttpMethod.Post, "api/v1/templates:test", new { template = target, sample = new { text = "x" }, include = new[] { "everything" } });
        var refused = new List<HttpStatusCode>();
        for (var attempt = 0; attempt <= 20; attempt++)
        {
            refused.Add((await Templates.SendAsync(owner, HttpMethod.Post, "api/v1/templates:test", new { template = target, sample = new { document = IdFactory.System.NewGuid().ToString() } })).Status);
        }

        unknown.Should().Be(HttpStatusCode.BadRequest);
        unknownProblem.GetProperty("code").GetString().Should().Be("template.test_invalid");
        refused.Take(20).Should().OnlyContain(code => code == HttpStatusCode.BadRequest);
        refused[^1].Should().Be(HttpStatusCode.TooManyRequests);
    }
}

/// <summary>Exporting templates and importing them into another tenant (C4.9).</summary>
[Trait("Category", "Component")]
public sealed class TemplateExportImportTests(TemplatesHost fixture) : IClassFixture<TemplatesHost>
{
    private static async Task<(HttpStatusCode Status, byte[] Body)> ExportAsync(PrismRagClient client, object request)
    {
        using var response = await client.Http.PostAsJsonAsync(new Uri("api/v1/templates:export", UriKind.Relative), request, Templates.Cancellation);
        return (response.StatusCode, await response.Content.ReadAsByteArrayAsync(Templates.Cancellation));
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> ImportAsync(PrismRagClient client, byte[] archive)
    {
        using var content = new ByteArrayContent(archive);
        content.Headers.ContentType = new MediaTypeHeaderValue("application/zip");
        using var response = await client.Http.PostAsync(new Uri("api/v1/templates:import", UriKind.Relative), content, Templates.Cancellation);
        return (response.StatusCode, JsonElement.Parse(await response.Content.ReadAsStringAsync(Templates.Cancellation)));
    }

    [Fact]
    public async Task A_round_trip__keeps_every_identity__and_a_second_import_finds_them_existing()
    {
        using var source = fixture.NewTenant(out _);
        using var target = fixture.NewTenant(out _);
        var parent = Templates.Name("base");
        var child = Templates.Name("child");
        await Templates.PublishAsync(source, parent, Templates.Retrieval(topK: 4));
        await Templates.PublishAsync(source, parent, Templates.Retrieval(topK: 5));
        var published = await Templates.PublishAsync(source, child, Templates.Retrieval(extends: parent + "@2", topK: 6));

        var (exported, archive) = await ExportAsync(source, new { templates = new[] { new { kind = "retrieval", name = child } } });
        var (first, report) = await ImportAsync(target, archive);
        var (second, again) = await ImportAsync(target, archive);

        exported.Should().Be(HttpStatusCode.OK);
        first.Should().Be(HttpStatusCode.OK, report.ToString());
        var imported = report.GetProperty("templates").EnumerateArray().ToList();
        imported.Select(entry => (entry.GetProperty("name").GetString(), entry.GetProperty("outcome").GetString())).Should().Equal((parent, "created"), (child, "created"));
        imported[1].GetProperty("identity").GetString().Should().Be(published.GetProperty("identity").GetString());
        imported[0].GetProperty("version").GetString().Should().Be("1", "the parent's version 2 in the source is the first in the target");
        second.Should().Be(HttpStatusCode.OK);
        again.GetProperty("templates").EnumerateArray().Should().OnlyContain(entry => entry.GetProperty("outcome").GetString() == "existed");
    }

    [Fact]
    public async Task An_archive_naming_a_function_no_plugin_supplies__reports_the_template_unresolved()
    {
        using var target = fixture.NewTenant(out _);
        var name = Templates.Name("needs-function");
        var document = new
        {
            template = "prism.rag/1.0",
            kind = "extraction",
            instructions = "Extract the terms.",
            tools = new[] { "nothing.here@1" },
            output = new { target = "artifact:notes", schema = new { type = "object" } },
        };
        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            await using (var manifest = await zip.CreateEntry("manifest.json").OpenAsync(Templates.Cancellation))
            {
                await manifest.WriteAsync(JsonSerializer.SerializeToUtf8Bytes(new
                {
                    format = "prism.rag.templates/1",
                    templates = new[] { new { kind = "extraction", name, version = 1, identity = "sha256:0", path = "templates/extraction/x.json" } },
                    skills = Array.Empty<object>(),
                }), Templates.Cancellation);
            }

            await using var entry = await zip.CreateEntry("templates/extraction/x.json").OpenAsync(Templates.Cancellation);
            await entry.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(document)), Templates.Cancellation);
        }

        var (status, report) = await ImportAsync(target, buffer.ToArray());

        status.Should().Be(HttpStatusCode.OK, report.ToString());
        var result = report.GetProperty("templates").EnumerateArray().Single();
        result.GetProperty("outcome").GetString().Should().Be("unresolved");
        result.GetProperty("message").GetString().Should().Contain("nothing.here");
    }
}

/// <summary>
/// <c>TCK-TEMPLATE</c> on the built-in ingestion templates (C4.9): each runs on a text sample up to its chunks, and gives
/// the recorded stages and counts. Set PRISM_RAG_TEMPLATE_KIT_WRITE=1 to record them again after a deliberate change.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class BuiltInTemplateKitTests(TrialHost fixture) : IClassFixture<TrialHost>
{
    private const string Sample = "# Leave\n\nAnnual leave is twenty-five days a year.\n\nCarry-over is five days at most.\n\n# Sickness\n\nTell your manager on the first day.";

    private static string RecordedPath => Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "TemplateKit.recorded.json");

    [Fact]
    public async Task The_built_in_ingestion_templates__give_their_recorded_stage_results()
    {
        using var owner = fixture.NewTenant(out _);
        var (_, list) = await Templates.SendAsync(owner, HttpMethod.Get, "api/v1/templates?kind=ingestion");
        var cases = list.EnumerateArray()
            .Select(item => item.GetProperty("name").GetString()!)
            .Where(name => name.StartsWith("builtin/", StringComparison.Ordinal))
            .Order(StringComparer.Ordinal)
            .Select(name => new PrismRag.Conformance.TemplateKitCase(name, new System.Text.Json.Nodes.JsonObject { ["reference"] = name + "@1", ["kind"] = "ingestion" }, new System.Text.Json.Nodes.JsonObject { ["text"] = Sample, ["fileName"] = "handbook.md", ["mediaType"] = "text/markdown" }, "chunk"))
            .ToList();
        var write = Environment.GetEnvironmentVariable("PRISM_RAG_TEMPLATE_KIT_WRITE") == "1";
        var recorded = !write && File.Exists(RecordedPath) ? System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(RecordedPath, Templates.Cancellation)) as System.Text.Json.Nodes.JsonObject : null;

        var (results, faults) = await PrismRag.Conformance.TemplateKit.RunAsync(
            cases,
            (_, _) => Task.FromResult<JsonElement?>(null),
            async (request, _) =>
            {
                var (status, answer) = await Templates.SendAsync(owner, HttpMethod.Post, "api/v1/templates:test", request);
                status.Should().Be(HttpStatusCode.OK, answer.ToString());
                return answer;
            },
            recorded,
            Templates.Cancellation);

        if (write)
        {
            await File.WriteAllTextAsync(RecordedPath, results.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n", Templates.Cancellation);
        }

        cases.Should().HaveCountGreaterThanOrEqualTo(12, "every built-in ingestion template is in the set");
        if (!write)
        {
            recorded.Should().NotBeNull("the recorded results are committed beside the test; record them with PRISM_RAG_TEMPLATE_KIT_WRITE=1");
        }

        faults.Should().BeEmpty();
    }
}
