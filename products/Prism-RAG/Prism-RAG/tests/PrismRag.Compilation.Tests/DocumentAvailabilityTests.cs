using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Client;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Compilation.Tests;

/// <summary>
/// The API host with the ingestion and compilation roles, the text parser, the built-in chunkers and analyser, the stub
/// compilers, and a scheduler that waits no quiet period; an owner with a team workspace and the scripted provider.
/// </summary>
public sealed class CompilationApiHost : IAsyncLifetime
{
    public const string Email = "compilation-owner@example.com";

    private PostgresFixture? _server;

    private ApiTestHost? _host;

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    internal StubDocumentCompiler DocumentCompiler { get; } = new();

    internal StubDatasetCompiler DatasetCompiler { get; } = new();

    public string Team { get; private set; } = string.Empty;

    public static string EmbeddingModel => $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}";

    public async ValueTask InitializeAsync()
    {
        _server = await CompilationServer.ServerAsync();
        _host = await ApiTestHost.StartAsync(_server, new ApiTestHostOptions
        {
            Plugins = [typeof(PrismRag.Plugins.Parsing.Text.ParsingTextPlugin).Assembly, typeof(PrismRag.Plugins.Chunking.ChunkingPlugin).Assembly, typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly],
            Settings = new Dictionary<string, string?>
            {
                ["Prism:Rag:Host:Roles"] = "ingestion,compilation",
                ["Prism:Rag:Jobs:Queues:ingestion:Concurrency"] = "2",
                ["Prism:Rag:Plugins:Load:Enabled:1"] = "parsing.text",
                ["Prism:Rag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                ["Prism:Rag:Plugins:Load:Enabled:3"] = "analysis.standard",
                ["Prism:Rag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.200",
                ["Prism:Rag:Ingestion:Indexing:GuardDelay"] = "00:00:00.400",
                ["Prism:Rag:Compilation:Scheduler:QuietPeriod"] = "00:00:00",
                ["Prism:Rag:Compilation:Scheduler:PollInterval"] = "00:00:00.200",
            },
            Configure = builder =>
            {
                builder.Services.AddSingleton<IKnowledgeCompiler>(DocumentCompiler);
                builder.Services.AddSingleton<IKnowledgeCompiler>(DatasetCompiler);
            },
        }, TestContext.Current.CancellationToken);

        var cancellation = TestContext.Current.CancellationToken;
        Host.Identities.Register(Email, platformAdmin: true);

        using var owner = Connect(Email);
        Team = Host.Identities.CreateTenant(Host.Identities[Email]);
        owner.Workspace = Team;
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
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

    public static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative))
        {
            Content = body switch
            {
                null => null,
                string json => new StringContent(json, Encoding.UTF8, "application/json"),
                _ => JsonContent.Create(body),
            },
        };
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.Length == 0 ? default : JsonElement.Parse(text).Clone());
    }

    /// <summary>Waits until the condition holds of what the path answers, and answers that.</summary>
    public static async Task<JsonElement> WaitForAsync(PrismRagClient client, string path, Func<JsonElement, bool> condition, string what)
    {
        var until = TimeProvider.System.GetUtcNow() + TimeSpan.FromMinutes(2);
        while (true)
        {
            var (status, body) = await SendAsync(client, HttpMethod.Get, path);
            status.Should().Be(HttpStatusCode.OK, body.ToString());
            if (condition(body))
            {
                return body;
            }

            if (TimeProvider.System.GetUtcNow() > until)
            {
                throw new TimeoutException($"{what} did not happen: {body}");
            }

            await Task.Delay(100, TestContext.Current.CancellationToken);
        }
    }
}

[Trait("Category", "Integration")]
public sealed class DocumentAvailabilityTests(CompilationApiHost host) : IClassFixture<CompilationApiHost>
{
    // Publishes a tenant template from its document, through the template routes.
    private static async Task PublishAsync(PrismRag.Client.PrismRagClient owner, string kind, string name, object document)
    {
        var (saved, draft) = await CompilationApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/templates/{kind}/{name}/draft", new { baseHash = (string?)null, document });
        saved.Should().Be(HttpStatusCode.OK, draft.ToString());
        var (published, version) = await CompilationApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/templates/{kind}/{name}:publish", new { draftHash = draft.GetProperty("draftHash").GetString() });
        published.Should().Be(HttpStatusCode.OK, version.ToString());
    }

    private static string Status(JsonElement status, string kind) =>
        status.GetProperty("kinds").EnumerateArray().FirstOrDefault(entry => entry.GetProperty("kind").GetString() == kind) is { ValueKind: JsonValueKind.Object } found
            ? found.GetProperty("state").GetString()!
            : "none";

    [Fact]
    public async Task A_document__is_available_while_its_dataset_still_compiles()
    {
        using var owner = await host.OwnerAsync();
        host.DatasetCompiler.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        // The compile stage of an ingestion template (C7.1): a compilation template with a document-scope and a dataset-scope
        // compiler, named by an ingestion template the dataset is pinned to.
        await PublishAsync(owner, "compilation", "energy", new { template = "prism.rag/1.0", kind = "compilation", compilers = new object[] { new { compiler = "stub.page_index", globalRules = "Be brief." }, new { compiler = "stub.wiki", scope = "dataset" } } });
        await PublishAsync(owner, "ingestion", "energy-compiled", new { template = "prism.rag/1.0", kind = "ingestion", extends = "builtin/general@1", stages = new { compile = "energy" } });

        var (datasetCreated, dataset) = await CompilationApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = "Energy", embeddingModel = CompilationApiHost.EmbeddingModel, templates = new[] { "energy-compiled" } });
        datasetCreated.Should().Be(HttpStatusCode.Created, dataset.ToString());
        var datasetId = dataset.GetProperty("id").GetString()!;

        using var upload = new MultipartFormDataContent { { new ByteArrayContent(Encoding.UTF8.GetBytes("# Solar\n\nPanels turn sunlight into electricity.\n\nBatteries store it for the night.\n")), "files", "solar.md" } };
        using var response = await owner.Http.PostAsync(new Uri($"api/v1/datasets/{datasetId}/documents?autoParse=true", UriKind.Relative), upload, TestContext.Current.CancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        var documents = await CompilationApiHost.WaitForAsync(owner, $"api/v1/datasets/{datasetId}/documents", body => body.GetProperty("items").EnumerateArray().All(item => item.GetProperty("status").GetString() is "succeeded" or "failed"), "The ingestion");
        var compiling = await CompilationApiHost.WaitForAsync(owner, $"api/v1/datasets/{datasetId}/compilation/status", body => Status(body, "wiki") == "running", "The dataset compilation");

        documents.GetProperty("items")[0].GetProperty("status").GetString().Should().Be("succeeded", "the document never waits for its dataset's compilation (FR-KC-020)");
        Status(compiling, "page_index").Should().Be("idle");
        var documentId = documents.GetProperty("items")[0].GetProperty("id").GetString()!;
        var (_, chunks) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{datasetId}/documents/{documentId}/chunks");
        chunks.ToString().Should().Contain("About Solar", "the summary record was indexed with the document's chunks");

        // A question only the summary answers retrieves the summary record (FR-KC-030).
        var (retrieved, results) = await CompilationApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/retrieval", new { question = "synopsis", datasets = new[] { datasetId }, settings = new { similarityThreshold = 0.0 } });
        retrieved.Should().Be(HttpStatusCode.OK, results.ToString());
        var first = results.GetProperty("chunks")[0];
        (first.GetProperty("kind").GetString(), first.GetProperty("text").GetString()).Should().Be(("summary", "About Solar, in synopsis"), results.ToString());

        host.DatasetCompiler.Gate.SetResult();
        var done = await CompilationApiHost.WaitForAsync(owner, $"api/v1/datasets/{datasetId}/compilation/status", body => Status(body, "wiki") == "idle", "The end of the dataset compilation");
        done.GetProperty("kinds").EnumerateArray().Should().OnlyContain(kind => kind.GetProperty("lastSuccessAt").ValueKind == JsonValueKind.String);

        var (regenerated, regeneration) = await CompilationApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/datasets/{datasetId}/artifacts:regenerate", new { kind = "wiki" });
        regenerated.Should().Be(HttpStatusCode.Accepted, regeneration.ToString());
        regeneration.GetProperty("enqueued").GetInt32().Should().Be(1);
    }
}
