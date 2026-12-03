using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Documents;
using PrismRag.Client;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using Generated = PrismRag.Client.Generated.Models;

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
                ["PrismRag:Host:Roles"] = "ingestion,compilation",
                ["PrismRag:Jobs:Queues:ingestion:Concurrency"] = "2",
                ["PrismRag:Plugins:Load:Enabled:1"] = "parsing.text",
                ["PrismRag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                ["PrismRag:Plugins:Load:Enabled:3"] = "analysis.standard",
                ["PrismRag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.200",
                ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.400",
                ["PrismRag:Compilation:Scheduler:QuietPeriod"] = "00:00:00",
                ["PrismRag:Compilation:Scheduler:PollInterval"] = "00:00:00.200",
            },
            Configure = builder =>
            {
                builder.Services.AddSingleton<IKnowledgeCompiler>(DocumentCompiler);
                builder.Services.AddSingleton<IKnowledgeCompiler>(DatasetCompiler);
            },
        }, TestContext.Current.CancellationToken);

        var cancellation = TestContext.Current.CancellationToken;
        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: cancellation);
        }

        using var owner = Connect();
        await owner.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: cancellation);
        Team = (await owner.V1.Workspaces.PostAsync(new Generated.CreateWorkspaceRequest { Name = "Compilation team" }, cancellationToken: cancellation))!.Id!;
        owner.Workspace = Team;
        (await SendAsync(owner, HttpMethod.Post, "api/v1/provider-instances", new { providerId = ScriptedModelProvider.ProviderId, name = "main", apiKey = ScriptedModelProvider.ValidKey })).Status.Should().Be(HttpStatusCode.Created);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    public PrismRagClient Connect() => PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = Host.Address, Transport = Host.CreateHandler(), MaxRetries = 0 });

    public async Task<PrismRagClient> OwnerAsync()
    {
        var client = Connect();
        await client.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
        client.Workspace = Team;
        return client;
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
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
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
    private static string Canvas(string group) => JsonSerializer.Serialize(new
    {
        schemaVersion = "1.0",
        kind = "pipeline",
        nodes = new object[]
        {
            new { id = "begin", type = "begin" },
            new { id = "parse", type = "parser" },
            new { id = "chunk", type = "chunker.token" },
            new { id = "compile", type = "compiler", config = new { templateGroup = group } },
            new { id = "index", type = "indexer" },
        },
        edges = new object[] { new { from = "begin", to = "parse" }, new { from = "parse", to = "chunk" }, new { from = "chunk", to = "compile" }, new { from = "compile", to = "index" } },
    });

    private static string Status(JsonElement status, string kind) =>
        status.GetProperty("kinds").EnumerateArray().FirstOrDefault(entry => entry.GetProperty("kind").GetString() == kind) is { ValueKind: JsonValueKind.Object } found
            ? found.GetProperty("state").GetString()!
            : "none";

    [Fact]
    public async Task A_document__is_available_while_its_dataset_still_compiles()
    {
        using var owner = await host.OwnerAsync();
        host.DatasetCompiler.Gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (created, group) = await CompilationApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/compilation-template-groups", new { name = "Energy", templates = new object[] { new { kind = "page_index", globalRules = "Be brief." }, new { kind = "wiki" } } });
        created.Should().Be(HttpStatusCode.Created, group.ToString());
        var groupId = group.GetProperty("id").GetString()!;
        var (pipelineCreated, pipeline) = await CompilationApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/pipelines", $$"""{"name":"Compiled","sharingScope":"private","canvas":{{Canvas(groupId)}}}""");
        pipelineCreated.Should().Be(HttpStatusCode.Created, pipeline.ToString());
        var (published, version) = await CompilationApiHost.SendAsync(owner, HttpMethod.Post, $"api/v1/pipelines/{pipeline.GetProperty("id").GetString()}:publish", new { });
        published.Should().Be(HttpStatusCode.Created, version.ToString());
        using (var sample = new ByteArrayContent(Encoding.UTF8.GetBytes("# Sample\n\nA sample is compiled by no one.\n")))
        {
            using var tested = await owner.Http.PostAsync(new Uri($"api/v1/pipelines/{pipeline.GetProperty("id").GetString()}:test?name=sample.md", UriKind.Relative), sample, TestContext.Current.CancellationToken);
            var events = await tested.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
            events.Should().Contain("\"status\":\"succeeded\"", "a test run passes the compiler by");
            host.DocumentCompiler.Settings.Should().BeEmpty("a test run's sample belongs to no dataset");
        }

        var (datasetCreated, dataset) = await CompilationApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = "Energy", embeddingModel = CompilationApiHost.EmbeddingModel, pipelineVersionId = version.GetProperty("id").GetString() });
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

    [Fact]
    public async Task Template_groups__are_created__read__replaced__listed_and_deleted_through_the_routes()
    {
        using var owner = await host.OwnerAsync();

        var (builtinsStatus, builtins) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/compilation-templates/builtins");
        var (invalid, problem) = await CompilationApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/compilation-template-groups", new { name = "Bad", templates = new object[] { new { kind = "page_index", settings = new { depth = 12 } } } });
        var (created, group) = await CompilationApiHost.SendAsync(owner, HttpMethod.Post, "api/v1/compilation-template-groups", new { name = "Contracts", sharingScope = "workspace", templates = new object[] { new { kind = "page_index", settings = new { depth = 2 } }, new { kind = "wiki" } } });
        var id = group.GetProperty("id").GetString()!;
        var (read, fetched) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/compilation-template-groups/{id}");
        var (replaced, replacement) = await CompilationApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/compilation-template-groups/{id}", new { name = "Contracts, again", templates = new object[] { new { kind = "wiki", globalRules = "Cite the clause." }, new { kind = "page_index" } } });
        var (badReplace, _) = await CompilationApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/compilation-template-groups/{id}", new { name = "Contracts", templates = new object[] { new { kind = "wiki" }, new { kind = "wiki" } } });
        var (shared, sharedGroup) = await CompilationApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/compilation-template-groups/{id}", new { name = "Contracts, again", sharingScope = "workspace", templates = new object[] { new { kind = "wiki", globalRules = "Cite the clause." }, new { kind = "page_index" } } });
        var (notAGroup, _) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/compilation-template-groups/not-a-group");
        var (_, listed) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, "api/v1/compilation-template-groups");
        var (deleted, _) = await CompilationApiHost.SendAsync(owner, HttpMethod.Delete, $"api/v1/compilation-template-groups/{id}");
        var (gone, _) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/compilation-template-groups/{id}");
        var (goneReplace, _) = await CompilationApiHost.SendAsync(owner, HttpMethod.Put, $"api/v1/compilation-template-groups/{id}", new { name = "Gone" });
        var (missingDataset, _) = await CompilationApiHost.SendAsync(owner, HttpMethod.Get, $"api/v1/datasets/{SharedKernel.Ids.DatasetId.New()}/compilation/status");

        builtinsStatus.Should().Be(HttpStatusCode.OK);
        builtins.EnumerateArray().Select(builtin => (builtin.GetProperty("kind").GetString(), builtin.GetProperty("scope").GetString())).Should().Equal(("page_index", "document"), ("wiki", "dataset"));
        invalid.Should().Be(HttpStatusCode.BadRequest, problem.ToString());
        created.Should().Be(HttpStatusCode.Created, group.ToString());
        read.Should().Be(HttpStatusCode.OK);
        fetched.GetProperty("templates")[0].GetProperty("settings").GetProperty("depth").GetInt32().Should().Be(2);
        replaced.Should().Be(HttpStatusCode.OK, replacement.ToString());
        replacement.GetProperty("name").GetString().Should().Be("Contracts, again");
        replacement.GetProperty("templates").EnumerateArray().Select(template => template.GetProperty("kind").GetString()).Should().Equal("page_index", "wiki");
        listed.EnumerateArray().Select(item => item.GetProperty("id").GetString()).Should().Contain(id);
        badReplace.Should().Be(HttpStatusCode.BadRequest);
        replacement.GetProperty("sharingScope").GetString().Should().Be("private", "the replacement left the scope out");
        shared.Should().Be(HttpStatusCode.OK, sharedGroup.ToString());
        sharedGroup.GetProperty("sharingScope").GetString().Should().Be("workspace");
        notAGroup.Should().Be(HttpStatusCode.NotFound);
        deleted.Should().Be(HttpStatusCode.NoContent);
        gone.Should().Be(HttpStatusCode.NotFound);
        goneReplace.Should().Be(HttpStatusCode.NotFound);
        missingDataset.Should().Be(HttpStatusCode.NotFound);
    }
}
