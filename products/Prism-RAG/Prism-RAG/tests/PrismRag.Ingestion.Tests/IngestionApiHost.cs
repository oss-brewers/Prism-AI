using System.Net;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Client;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Domain;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Models;

namespace PrismRag.Ingestion.Tests;

/// <summary>Every pipeline is the test pipeline of one behaviour, whatever the dataset's template.</summary>
internal sealed class FixedPipelines(string behaviour) : IPipelineCatalog
{
    public string RefFor(EffectiveConfiguration configuration) => "test:" + behaviour;

    public IReadOnlyList<PrismRag.Ingestion.Stages.PlannedStage>? Plan(EffectiveConfiguration configuration) => TestPipelines.ForTemplate(behaviour);
}

/// <summary>
/// The API host on a test server with an owner, a team workspace with the scripted provider's embedding model as its
/// default, and a dataset. With <c>runsJobs</c> it also has the ingestion role, serves the queue and runs the test
/// pipeline of the behaviour given, with the stub stages.
/// </summary>
internal sealed class IngestionApiHost : IAsyncDisposable
{
    public const string Email = "ingestion-owner@example.com";

    private IngestionApiHost(ApiTestHost host, StageLog log)
    {
        Host = host;
        Log = log;
    }

    public ApiTestHost Host { get; }

    public StageLog Log { get; }

    public string Team { get; private set; } = string.Empty;

    public string Dataset { get; private set; } = string.Empty;

    public static async Task<IngestionApiHost> StartAsync(bool runsJobs = false, string behaviour = "ok", bool realPipeline = false, IReadOnlyDictionary<string, string?>? extra = null, Action<Microsoft.AspNetCore.Builder.WebApplicationBuilder>? configure = null, IReadOnlyList<System.Reflection.Assembly>? plugins = null, bool postgresSearch = false)
    {
        var log = new StageLog();
        var settings = new Dictionary<string, string?>();
        if (runsJobs)
        {
            settings["Prism:Rag:Host:Roles"] = "ingestion";
            settings["Prism:Rag:Jobs:Queues:ingestion:Concurrency"] = "2";
        }

        if (realPipeline)
        {
            // The parsers, chunkers and text analyser the hosts ship, and a short guard: longer than the transition set is kept.
            settings["Prism:Rag:Plugins:Load:Enabled:1"] = "parsing.text";
            settings["Prism:Rag:Plugins:Load:Enabled:2"] = "parsing.web";
            settings["Prism:Rag:Plugins:Load:Enabled:3"] = "parsing.office";
            settings["Prism:Rag:Plugins:Load:Enabled:4"] = "parsing.pdf";
            settings["Prism:Rag:Plugins:Load:Enabled:5"] = "chunking.builtin";
            settings["Prism:Rag:Plugins:Load:Enabled:6"] = "analysis.standard";
            settings["Prism:Rag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.200";
            settings["Prism:Rag:Ingestion:Indexing:GuardDelay"] = "00:00:00.400";
        }

        foreach (var (key, value) in extra ?? new Dictionary<string, string?>())
        {
            settings[key] = value;
        }

        var server = await IngestionServer.ServerAsync();
        var host = await ApiTestHost.StartAsync(server, new ApiTestHostOptions
        {
            Settings = settings,
            PostgresSearch = postgresSearch,
            Plugins = realPipeline
                ?
                [
                    typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly,
                    typeof(PrismRag.Plugins.Parsing.Web.ParsingWebPlugin).Assembly,
                    typeof(PrismRag.Plugins.Parsing.Office.ParsingOfficePlugin).Assembly,
                    typeof(PrismRag.Plugins.Parsing.Pdf.ParsingPdfPlugin).Assembly,
                    typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly,
                    typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly,
                    .. plugins ?? [],
                ]
                : [],
            Configure = realPipeline ? configure : builder =>
            {
                builder.Services.Replace(ServiceDescriptor.Singleton<IPipelineCatalog>(new FixedPipelines(behaviour)));
                builder.Services.RemoveAll<PrismRag.Ingestion.Stages.IIngestionStage>();
                foreach (var stage in TestPipelines.Stages(log))
                {
                    builder.Services.AddSingleton(stage);
                }
            },
        }, TestContext.Current.CancellationToken);
        var api = new IngestionApiHost(host, log);
        await api.SetUpAsync();
        return api;
    }

    public PrismRagClient Connect() => PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.CreateHandler(), MaxRetries = 0 });

    /// <summary>A client that acts as the user registered under the address, with a token for each request.</summary>
    public PrismRagClient Connect(string email) => PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.Identities.Handler(Host.Identities[email], Host.CreateHandler()), MaxRetries = 0 });

    public Task<PrismRagClient> OwnerAsync()
    {
        var client = Connect(Email);
        client.Workspace = Team;
        return Task.FromResult(client);
    }

    /// <summary>Uploads files to the dataset and answers their document ids.</summary>
    public async Task<List<string>> UploadAsync(PrismRagClient client, int count, bool autoParse = false)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var body = new MultipartFormDataContent();
        for (var index = 0; index < count; index++)
        {
            body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes($"document {index} {Guid.CreateVersion7():N}")), "files", $"file-{index}.txt");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/datasets/{Dataset}/documents{(autoParse ? "?autoParse=true" : string.Empty)}", UriKind.Relative)) { Content = body };
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.Created, text);
        return [.. JsonElement.Parse(text).EnumerateArray().Select(document => document.GetProperty("id").GetString()!)];
    }

    /// <summary>
    /// Publishes an ingestion template that extends the general one with the parse stage given, and pins the dataset to it:
    /// parser settings are a template's (C7.1), not the dataset's.
    /// </summary>
    public async Task PinParseStageAsync(PrismRagClient owner, string name, object parse)
    {
        var document = new { template = "prism.rag/1.0", kind = "ingestion", extends = "builtin/general@1", stages = new { parse } };
        var (saved, draft) = await SendAsync(owner, HttpMethod.Put, $"api/v1/templates/ingestion/{name}/draft", new { baseHash = (string?)null, document });
        saved.Should().Be(HttpStatusCode.OK, draft.ToString());
        var (published, version) = await SendAsync(owner, HttpMethod.Post, $"api/v1/templates/ingestion/{name}:publish", new { draftHash = draft.GetProperty("draftHash").GetString() });
        published.Should().Be(HttpStatusCode.OK, version.ToString());
        var (pinned, pins) = await SendAsync(owner, HttpMethod.Put, $"api/v1/datasets/{Dataset}/templates", new { templates = new[] { name } });
        pinned.Should().Be(HttpStatusCode.OK, pins.ToString());
    }

    public static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.Length == 0 ? default : JsonElement.Parse(text).Clone());
    }

    /// <summary>
    /// Sends a request, and sends it again while the host answers that the database does not answer (503,
    /// <c>database.unavailable</c>, "try again shortly"), for a minute at most: a host of the integration tier, beside many
    /// others on one server, can find a check of its database slow for a moment.
    /// </summary>
    public static async Task<(HttpStatusCode Status, JsonElement Body)> SendPatientlyAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        for (var attempt = 1; ; attempt++)
        {
            var answer = await SendAsync(client, method, path, body);
            if (answer.Status != HttpStatusCode.ServiceUnavailable || attempt == 240
                || answer.Body.ValueKind != JsonValueKind.Object || !answer.Body.TryGetProperty("code", out var code) || code.GetString() != "database.unavailable")
            {
                return answer;
            }

            await Task.Delay(250, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>Uploads named files to the dataset and answers their document ids by name.</summary>
    public async Task<Dictionary<string, string>> UploadFilesAsync(PrismRagClient client, IEnumerable<(string Name, byte[] Content)> files, bool autoParse = true, string? dataset = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var body = new MultipartFormDataContent();
        foreach (var (name, content) in files)
        {
            body.Add(new ByteArrayContent(content), "files", name);
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/datasets/{dataset ?? Dataset}/documents{(autoParse ? "?autoParse=true" : string.Empty)}", UriKind.Relative)) { Content = body };
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.Created, text);
        return JsonElement.Parse(text).EnumerateArray().ToDictionary(document => document.GetProperty("name").GetString()!, document => document.GetProperty("id").GetString()!, StringComparer.Ordinal);
    }

    /// <summary>Waits until no document of the dataset is queued or running, and answers each document as the API shows it, by id.</summary>
    public async Task<Dictionary<string, JsonElement>> SettledAsync(PrismRagClient client, TimeSpan? within = null, string? dataset = null)
    {
        var until = TimeProvider.System.GetUtcNow() + (within ?? TimeSpan.FromMinutes(2));
        while (true)
        {
            var (status, body) = await SendPatientlyAsync(client, HttpMethod.Get, $"api/v1/datasets/{dataset ?? Dataset}/documents?limit=100");
            status.Should().Be(HttpStatusCode.OK, body.ToString());
            var items = (body.ValueKind == JsonValueKind.Array ? body : body.GetProperty("items")).EnumerateArray().ToList();
            if (items.Count > 0 && items.All(item => item.GetProperty("status").GetString() is not ("queued" or "running" or "pending")))
            {
                return items.ToDictionary(item => item.GetProperty("id").GetString()!, item => item.Clone(), StringComparer.Ordinal);
            }

            if (TimeProvider.System.GetUtcNow() > until)
            {
                throw new TimeoutException($"The documents did not settle: {string.Join(", ", items.Select(item => item.GetProperty("status").GetString()))}");
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }

    /// <summary>The records of a document in the dataset's collection, of every generation.</summary>
    public async Task<List<PrismRag.Abstractions.Search.IndexRecord>> RecordsAsync(string document, int dimensions = 64)
    {
        var search = Host.App.Services.GetRequiredService<PrismRag.Abstractions.Search.ISearchIndexProvider>();
        var index = search.GetIndex(PrismRag.Abstractions.Search.CollectionName.Chunks(dimensions));
        var records = new List<PrismRag.Abstractions.Search.IndexRecord>();
        var request = new PrismRag.Abstractions.Search.ScanRequest(new PrismRag.Abstractions.Search.IndexScope(SharedKernel.Ids.TenantId.Parse(Team), SharedKernel.Ids.DatasetId.Parse(Dataset)))
        {
            Filter = PrismRag.Abstractions.Search.Filter.Eq(PrismRag.Abstractions.Search.IndexFields.DocumentId, document),
            Fields = PrismRag.Abstractions.Search.FieldSelection.All,
            IncludeUnavailable = true,
        };
        await foreach (var record in index.ScanAsync(request, TestContext.Current.CancellationToken))
        {
            records.Add(record);
        }

        return records;
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();

    private async Task SetUpAsync()
    {
        var cancellation = TestContext.Current.CancellationToken;
        Host.Identities.Register(Email, platformAdmin: true);

        using var owner = Connect(Email);
        Team = Host.Identities.CreateTenant(Host.Identities[Email]);
        owner.Workspace = Team;
        var (status, dataset) = await SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = "Ingested", embeddingModel = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" });
        status.Should().Be(HttpStatusCode.Created, dataset.ToString());
        Dataset = dataset.GetProperty("id").GetString()!;
    }
}
