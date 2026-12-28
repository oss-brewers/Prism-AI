using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Client;

namespace PrismRag.E2E.Tests;

/// <summary>
/// The Standard profile of <c>deploy/compose/standard</c> (WP-5.14, implementation document 13, section 4) with its two
/// profiles on: <c>layout</c>, whose job installs the layout model pack before the worker starts, and <c>qdrant</c>, with
/// Qdrant selected as the search store. The pack is copied from this machine's layout assets (<c>./build.ps1
/// layout-assets</c>) as an offline bundle when they are there, and downloaded from its sources otherwise. Qdrant's REST
/// port is published on this machine for the tests to look into it.
/// </summary>
public sealed class StandardComposeFixture : ComposeFixture
{
    /// <summary>The pack the profile installs.</summary>
    public const string Pack = "c-balanced";

    /// <summary>The port Qdrant's REST API is published on.</summary>
    public int QdrantPort { get; } = FreePort();

    /// <summary>The pack's files on this machine, when they are there.</summary>
    public static string? Bundle
    {
        get
        {
            var assets = Environment.GetEnvironmentVariable("PRISM_RAG_LAYOUT_ASSETS") is { Length: > 0 } configured ? configured : Path.Combine(SolutionRoot(), ".layout");
            var folder = Path.Combine(assets, "models", Pack);
            return File.Exists(Path.Combine(folder, "manifest.json")) ? folder : null;
        }
    }

    protected override string Profile => "standard";

    // The first start installs the pack, which may download it.
    protected override TimeSpan WaitFor => TimeSpan.FromMinutes(15);

    protected override IEnumerable<(string Image, string Project)> Images =>
    [
        .. base.Images,
        ("prism-rag-parser", "src/Hosts/PrismRag.Worker/PrismRag.Worker.csproj"),
        ("prism-rag-cli", "src/Hosts/PrismRag.Cli/PrismRag.Cli.csproj"),
    ];

    protected override IReadOnlyDictionary<string, string> Settings => new Dictionary<string, string>
    {
        ["COMPOSE_PROFILES"] = "layout,qdrant",
        ["PRISM_RAG_SEARCH_PROVIDER"] = "qdrant",
        ["PRISM_RAG_MODEL_PACK"] = Pack,
    };

    protected override string TestOverride
    {
        get
        {
            var text = $$"""
                services:
                  api:
                    extra_hosts: ["host.docker.internal:host-gateway"]
                    environment:
                {{ModelSettings}}
                  worker:
                    extra_hosts: ["host.docker.internal:host-gateway"]
                    environment:
                {{ModelSettings}}
                  qdrant:
                    ports: ["127.0.0.1:{{QdrantPort}}:6333"]
                """;
            return Bundle is not { } bundle ? text : text + $$"""

                  model-pack:
                    command: ["admin", "models", "install", "{{Pack}}", "--dir", "/var/lib/prismrag/models", "--bundle", "/bundle"]
                    volumes:
                      - type: bind
                        source: "{{bundle.Replace('\\', '/')}}"
                        target: /bundle
                        read_only: true
                """;
        }
    }
}

/// <summary>The tests that share one Standard deployment, one after the other.</summary>
[CollectionDefinition(Name)]
public sealed class StandardComposeDeployment : ICollectionFixture<StandardComposeFixture>
{
    public const string Name = "Compose standard deployment";
}

/// <summary>
/// <c>ComposeStandardSmokeTests</c> (WP-5.14): the Standard profile with a separate worker reaches healthy; ingestion runs
/// in the worker container; the <c>layout</c> job installs the model pack, which the worker's parser host reads; and the
/// <c>qdrant</c> profile serves search.
/// </summary>
[Trait("Category", "E2E")]
[Collection(StandardComposeDeployment.Name)]
public sealed class ComposeStandardSmokeTests(StandardComposeFixture fixture)
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Up__reaches_healthy__with_the_API_and_the_worker_in_containers_of_their_own()
    {
        var migrator = await fixture.InspectAsync("migrator");
        var api = await fixture.InspectAsync("api");
        var worker = await fixture.InspectAsync("worker");

        migrator.GetProperty("State").GetProperty("ExitCode").GetInt32().Should().Be(0);
        foreach (var host in new[] { api, worker })
        {
            host.GetProperty("State").GetProperty("Health").GetProperty("Status").GetString().Should().Be("healthy");
            host.GetProperty("Config").GetProperty("User").GetString().Should().Be("1654");
            host.GetProperty("HostConfig").GetProperty("ReadonlyRootfs").GetBoolean().Should().BeTrue();
            migrator.GetProperty("State").GetProperty("FinishedAt").GetDateTimeOffset().Should().BeBefore(host.GetProperty("State").GetProperty("StartedAt").GetDateTimeOffset());
        }

        api.GetProperty("Config").GetProperty("Image").GetString().Should().StartWith($"{ComposeFixture.ImagePrefix}/prism-rag:");
        worker.GetProperty("Config").GetProperty("Image").GetString().Should().StartWith($"{ComposeFixture.ImagePrefix}/prism-rag-parser:");
        Variables(api).Should().Contain("Prism__Rag__Host__Roles=api").And.NotContain(variable => variable.StartsWith("Prism__Rag__Jobs__Queues", StringComparison.Ordinal));
        Variables(worker).Should().Contain("Prism__Rag__Jobs__Queues__ingestion__Concurrency=1");
    }

    [Fact]
    public async Task Ingestion__runs_in_the_worker_container__and_the_Qdrant_profile_serves_search()
    {
        var client = await Journey.AdministratorAsync(fixture);
        // The worker's own container, stopped and started by Docker: Compose would run its finished dependencies again.
        var worker = await fixture.ContainerAsync("worker");
        var stopped = await ComposeFixture.DockerAsync(["stop", worker]);
        stopped.ExitCode.Should().Be(0, stopped.Output);
        string dataset;
        try
        {
            dataset = (await Journey.SendAsync(client, HttpMethod.Post, "rag/v1/datasets", new { name = "Fleet" })).GetProperty("id").GetString()!;
            await UploadAsync(client, dataset, "vans.txt", "text/plain", System.Text.Encoding.UTF8.GetBytes("Every delivery van is serviced at the Harwell depot each spring."));
            await Task.Delay(TimeSpan.FromSeconds(10), Cancellation);
            (await StatusAsync(client, dataset)).Should().NotBe("succeeded", "the API container runs no ingestion; the document waits for the worker");
        }
        finally
        {
            var started = await ComposeFixture.DockerAsync(["start", worker]);
            started.ExitCode.Should().Be(0, started.Output);
        }

        await SucceededAsync(client, dataset, TimeSpan.FromMinutes(3));
        var retrieved = await Journey.SendAsync(client, HttpMethod.Post, "rag/v1/retrieval", new { question = "Where are the delivery vans serviced?", datasets = new[] { dataset } });
        await using var services = new ServiceCollection().AddHttpClient().BuildServiceProvider();
        using var qdrant = services.GetRequiredService<IHttpClientFactory>().CreateClient();
        qdrant.BaseAddress = new Uri($"http://127.0.0.1:{fixture.QdrantPort}/");
        var collections = await qdrant.GetFromJsonAsync<JsonElement>("collections", Cancellation);

        retrieved.GetProperty("chunks")[0].GetProperty("text").GetString().Should().Contain("Harwell depot");
        var names = collections.GetProperty("result").GetProperty("collections").EnumerateArray().Select(collection => collection.GetProperty("name").GetString()!).ToList();
        names.Should().NotBeEmpty("the worker indexed the chunks in Qdrant");
        var points = 0L;
        foreach (var name in names)
        {
            var counted = await qdrant.PostAsJsonAsync($"collections/{name}/points/count", new { exact = true }, Cancellation);
            points += (await counted.Content.ReadFromJsonAsync<JsonElement>(Cancellation)).GetProperty("result").GetProperty("count").GetInt64();
        }

        points.Should().BePositive("the chunks are in Qdrant, the search store the profile selected");
    }

    [Fact]
    public async Task The_layout_job__installs_the_pack__which_the_worker_parses_with()
    {
        var job = await fixture.InspectAsync("model-pack");
        var verified = await fixture.ComposeAsync("run", "--rm", "-T", "--no-deps", "model-pack", "admin", "models", "verify", StandardComposeFixture.Pack, "--dir", "/var/lib/prismrag/models");
        var client = await Journey.AdministratorAsync(fixture);

        // The layout parser is chosen by an ingestion template of the tenant, which the dataset pins.
        var template = await Journey.TemplateAsync(client, "layout-manuals", new { parse = new { parser = "pdf.layout" } });
        var dataset = (await Journey.SendAsync(client, HttpMethod.Post, "rag/v1/datasets", new { name = "Manuals", templates = new[] { template } })).GetProperty("id").GetString()!;
        var pdf = await File.ReadAllBytesAsync(Path.Combine(ComposeFixture.SolutionRoot(), "tests", "fixtures", "corpus", "documents", "tenbury-bread-maker-user-guide.pdf"), Cancellation);
        await UploadAsync(client, dataset, "tenbury.pdf", "application/pdf", pdf);
        var document = await SucceededAsync(client, dataset, TimeSpan.FromMinutes(5));
        var parsed = await Journey.SendAsync(client, HttpMethod.Get, $"rag/v1/datasets/{dataset}/documents/{document}/parsed");

        job.GetProperty("State").GetProperty("ExitCode").GetInt32().Should().Be(0);
        verified.ExitCode.Should().Be(0, verified.Output);
        parsed.GetProperty("parserId").GetString().Should().Be("pdf.layout", "the worker's parser host read the page with the installed pack");
        parsed.GetProperty("blocks").GetArrayLength().Should().BePositive();
    }

    private static IEnumerable<string> Variables(JsonElement container) =>
        container.GetProperty("Config").GetProperty("Env").EnumerateArray().Select(variable => variable.GetString()!);

    private static async Task UploadAsync(PrismRagClient client, string dataset, string file, string mediaType, byte[] content)
    {
        using var body = new MultipartFormDataContent();
        var part = new ByteArrayContent(content);
        part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
        body.Add(part, "files", file);
        using var uploaded = await client.Http.PostAsync(new Uri($"rag/v1/datasets/{dataset}/documents?autoParse=true", UriKind.Relative), body, Cancellation);
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Cancellation));
    }

    private static async Task<string?> StatusAsync(PrismRagClient client, string dataset) =>
        (await Journey.SendAsync(client, HttpMethod.Get, $"rag/v1/datasets/{dataset}/documents")).GetProperty("items")[0].GetProperty("status").GetString();

    // Waits for the dataset's one document to be parsed and indexed; its id.
    private static async Task<string> SucceededAsync(PrismRagClient client, string dataset, TimeSpan within)
    {
        var until = Stopwatch.StartNew();
        while (true)
        {
            var document = (await Journey.SendAsync(client, HttpMethod.Get, $"rag/v1/datasets/{dataset}/documents")).GetProperty("items")[0];
            var status = document.GetProperty("status").GetString();
            if (status == "succeeded")
            {
                return document.GetProperty("id").GetString()!;
            }

            status.Should().NotBe("failed", document.ToString());
            until.Elapsed.Should().BeLessThan(within, "the document is parsed and indexed in time");
            await Task.Delay(1000, Cancellation);
        }
    }
}
