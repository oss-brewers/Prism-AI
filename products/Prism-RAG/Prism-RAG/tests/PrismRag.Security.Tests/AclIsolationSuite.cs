using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using PrismRag.Abstractions.Search;
using PrismRag.Access.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using PrismRag.Abstractions.Retrieval;

namespace PrismRag.Security.Tests;

/// <summary>
/// Document access lists on every entry point of retrieval (FR-CON-011; design document 07, section 3.3; WP-10.2). A
/// tenant-shared dataset holds an open document and a secret one whose source lets its owner, Alice, read it; Bob, an
/// editor of the tenant, asks through each entry point — the retrieval route by token and by key, the external retrieval
/// API, an answer over an echoing model (a Prism Gateway connection whose answer is its prompt), the attribution of a
/// citation to a passage handle of the secret document, every tool of the MCP server, the retrieval toolset in his scope,
/// and the routes of the document — and none answers with the secret document, while Alice's retrieval finds it. The
/// suite is generated: every route of the inference class is either probed here or named with the reason it reaches
/// documents through a probed one, and a new one fails it until it is.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed class AclIsolationSuite(PostgresFixture server) : IAsyncLifetime
{
    private const int Dimensions = 64;

    // The routes of the inference class this suite calls, by pattern.
    private static readonly HashSet<string> _probed = new(StringComparer.Ordinal)
    {
        "/rag/v1/retrieval/",
        "/rag/v1/external/retrieval",
        "/rag/v1/answers/",
        "/rag/v1/citations:attribute",
    };

    // The routes of the inference class that reach documents only through what is probed, with why. None at present:
    // assistants, agents, search apps, public embeds and the OpenAI-compatible API left with the carve-out (C3).
    private static readonly Dictionary<string, string> _throughProbed = new(StringComparer.Ordinal);

    private SecurityHost _host = null!;
    private Caller _alice = null!;
    private Caller _bob = null!;
    private TenantId _team;
    private string _dataset = string.Empty;
    private DocumentId _secret;
    private DocumentId _open;
    private string _secretName = string.Empty;
    private string _secretText = string.Empty;
    private string _openText = string.Empty;
    private string _bobKey = string.Empty;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        // The standard analyser, which keyword search and the agentic tools' keyword reads need.
        _host = await SecurityHost.StartAsync(server, new SecurityHostOptions
        {
            Plugins = [Type.GetType("PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin, PrismRag.Plugins.Analysis.Standard", throwOnError: true)!.Assembly],
            Settings = new Dictionary<string, string?> { ["Prism:Rag:Plugins:Load:Enabled:10"] = "analysis.standard" },
        });
        _alice = await _host.SignUpAsync("alice");
        _bob = await _host.SignUpAsync("bob");
        _team = await SecurityHost.TeamAsync(_alice, $"Acl-{IdFactory.System.NewGuid():N}", (_bob, "editor"));
        var created = await SecurityHost.ReadAsync<JsonElement>(await _alice.SendAsync(HttpMethod.Post, "/rag/v1/datasets", new { name = $"acl-{IdFactory.System.NewGuid():N}", sharingScope = "workspace", templates = new[] { "builtin/general@1" }, embeddingModel = EchoEmbedding }, _team));
        _dataset = created.GetProperty("id").GetString()!;
        var marker = IdFactory.System.NewGuid().ToString("N");
        _secretText = $"quokka secret {marker}";
        _openText = $"quokka open {marker}";
        (_secret, _secretName) = await UploadAsync($"secret-{marker}.txt", _secretText);
        (_open, _) = await UploadAsync($"open-{marker}.txt", _openText);
        await RestrictAsync();
        await IndexAsync();
        _bobKey = (await SecurityHost.ReadAsync<CreatedApiKeyResponse>(await _bob.SendAsync(HttpMethod.Post, "/rag/v1/api-keys", new CreateApiKeyRequest("acl", ["datasets:read", "agents:run"]), _team))).Secret;
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public void Every_route_of_the_inference_class__is_probed__or_reaches_documents_through_a_probed_one()
    {
        var routes = ((IEndpointRouteBuilder)_host.App).DataSources.SelectMany(source => source.Endpoints).OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<EndpointClassMetadata>()?.Class == EndpointClass.Inference)
            .Select(endpoint => "/" + (endpoint.RoutePattern.RawText ?? string.Empty).TrimStart('/'))
            .Distinct(StringComparer.Ordinal)
            .ToList();

        routes.Should().Contain(_probed, "the probed routes are of the inference class");
        routes.Where(route => !_probed.Contains(route) && !_throughProbed.Keys.Any(prefix => route.StartsWith(prefix, StringComparison.Ordinal)))
            .Should().BeEmpty("a new entry point of retrieval is probed here, or named with why it reaches documents through a probed one");
    }

    [Fact]
    public async Task The_control__the_owner_finds_the_secret_document__so_that_the_probes_would_see_it()
    {
        var answer = await RetrieveAsync(_alice);

        answer.Should().Contain(_secretText).And.Contain(_openText);
    }

    [Fact]
    public async Task The_retrieval_route__by_token_and_by_key__and_the_external_retrieval_api__leave_the_secret_out()
    {
        using var external = await KeySendAsync(HttpMethod.Post, "/rag/v1/external/retrieval", new { knowledge_id = _dataset, query = "quokka", retrieval_setting = new { top_k = 10, score_threshold = 0.0 } });
        var externalBody = await external.Content.ReadAsStringAsync(Cancellation);
        using var keyed = await KeySendAsync(HttpMethod.Post, "/rag/v1/retrieval/", new { question = "quokka", datasets = new[] { _dataset } });
        var keyedBody = await keyed.Content.ReadAsStringAsync(Cancellation);

        var session = await RetrieveAsync(_bob);

        session.Should().Contain(_openText).And.NotContain(_secretText);
        keyed.StatusCode.Should().Be(HttpStatusCode.OK, keyedBody);
        keyedBody.Should().Contain(_openText).And.NotContain(_secretText);
        external.StatusCode.Should().Be(HttpStatusCode.OK, externalBody);
        externalBody.Should().Contain(_openText).And.NotContain(_secretText);
    }

    [Fact]
    public async Task An_answer_over_an_echoing_model__leaves_the_secret_out()
    {
        // The echoing connection answers with its prompt, and the answer lists the passages it was given: a passage of the
        // secret document in the context would come back either way. No threshold, so that every passage the caller may read
        // is among the sources, whatever the scripted embeddings score.
        using var answered = await _bob.SendAsync(HttpMethod.Post, "/rag/v1/answers", new { question = "quokka", datasets = new[] { _dataset }, settings = new { similarityThreshold = 0.0 }, stream = false, answer = new { model = EchoChat } }, _team);
        var answer = await answered.Content.ReadAsStringAsync(Cancellation);
        using var streamed = await KeySendAsync(HttpMethod.Post, "/rag/v1/answers", new { question = "quokka", datasets = new[] { _dataset }, settings = new { similarityThreshold = 0.0 }, stream = true, answer = new { model = EchoChat } });
        var events = await streamed.Content.ReadAsStringAsync(Cancellation);

        answered.StatusCode.Should().Be(HttpStatusCode.OK, answer);
        answer.Should().NotContain(_secretText, "neither the answer nor its sources hold the secret document").And.NotContain(_secretName);
        streamed.StatusCode.Should().Be(HttpStatusCode.OK, events);

        // The stream's retrieval.completed names every passage given to the model; the answer's own sources are those it cites.
        events.Should().Contain(_open.ToString(), "the passages given to the model hold the open document").And.NotContain(_secret.ToString()).And.NotContain(_secretText).And.NotContain(_secretName);
    }

    [Fact]
    public async Task A_citation_attributed_to_a_handle_of_the_secret_passage__does_not_read_it_for_bob()
    {
        // Alice's retrieval gives the secret passage's handle; Bob, handed it, may not read the passage through it.
        using var retrieved = await _alice.SendAsync(HttpMethod.Post, "/rag/v1/retrieval", new { question = "quokka", datasets = new[] { _dataset } }, _team);
        var handle = (await SecurityHost.ReadAsync<JsonElement>(retrieved)).GetProperty("chunks").EnumerateArray()
            .Single(chunk => chunk.GetProperty("text").GetString()?.Contains(_secretText, StringComparison.Ordinal) == true).GetProperty("ref").GetString();
        var request = new { text = "The quokka speaks [ID:1].", sources = new[] { new { id = 1, @ref = handle } } };

        using var bobs = await _bob.SendAsync(HttpMethod.Post, "/rag/v1/citations:attribute", request, _team);
        var body = await bobs.Content.ReadAsStringAsync(Cancellation);
        using var alices = await _alice.SendAsync(HttpMethod.Post, "/rag/v1/citations:attribute", request, _team);

        handle.Should().NotBeNullOrEmpty("retrieval gives each passage a handle");
        bobs.StatusCode.Should().Be(HttpStatusCode.NotFound, body);
        body.Should().NotContain(_secretText).And.NotContain(_secretName);
        alices.StatusCode.Should().Be(HttpStatusCode.OK, "the owner of the access reads the passage through its handle");
    }

    [Fact]
    public async Task Every_mcp_tool__leaves_the_secret_out()
    {
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri("https://localhost/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {_bobKey}" },
            },
            _host.App.GetTestClient(),
            ownsHttpClient: true);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: Cancellation);
        var tools = await client.ListToolsAsync(cancellationToken: Cancellation);
        var answers = new List<string>();

        foreach (var tool in tools)
        {
            // Once naming the secret document, once naming none, so that a tool that reads every document is asked too.
            answers.Add(JsonSerializer.Serialize(await client.CallToolAsync(tool.Name, Arguments(tool.JsonSchema, nameDocument: true), cancellationToken: Cancellation)));
            answers.Add(JsonSerializer.Serialize(await client.CallToolAsync(tool.Name, Arguments(tool.JsonSchema, nameDocument: false), cancellationToken: Cancellation)));
        }

        tools.Should().NotBeEmpty();
        answers.Should().Contain(answer => answer.Contains(_openText, StringComparison.Ordinal), "a tool reads the open document");
        answers.Should().NotContain(answer => answer.Contains(_secretText, StringComparison.Ordinal) || answer.Contains(_secretName, StringComparison.Ordinal));
    }

    // What a tool answered, or the code it refused with: naming a document the caller may not read is not found for them.
    private static string Answered<T>(PrismRag.SharedKernel.Result<T> result) => result.IsSuccess ? JsonSerializer.Serialize(result.Value) : result.Error.Code;

    [Fact]
    public async Task The_retrieval_toolset__and_the_retrieval_service__in_the_callers_scope__leave_the_secret_out()
    {
        await using var scope = _host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(_team, _bob.User, WorkspaceRole.Editor);
        var toolset = scope.ServiceProvider.GetRequiredService<IRetrievalToolset>();
        var answers = new List<string>();
        foreach (var chunkScope in new[] { new ChunkScope([DatasetId.Parse(_dataset)]), new ChunkScope([DatasetId.Parse(_dataset)]) { Documents = [_secret, _open] } })
        {
            answers.Add(Answered(await toolset.GrepAsync(chunkScope, "(?i)quokka", Cancellation)));
            answers.Add(Answered(await toolset.SearchKeywordAsync(chunkScope, ["quokka"], Cancellation)));
            answers.Add(Answered(await toolset.SearchSemanticAsync(chunkScope, ["quokka"], Cancellation)));
        }

        var retrieved = await scope.ServiceProvider.GetRequiredService<IRetrievalService>().RetrieveAsync(new RetrievalRequest("quokka", [DatasetId.Parse(_dataset)]), Cancellation);
        var named = await scope.ServiceProvider.GetRequiredService<IChunkReader>().ListAsync(new ChunkScope([DatasetId.Parse(_dataset)]) { Documents = [_secret] }, _secret, [], 1, Cancellation);

        answers.Should().Contain(answer => answer.Contains(_openText, StringComparison.Ordinal));
        answers.Should().NotContain(answer => answer.Contains(_secretText, StringComparison.Ordinal));
        retrieved.Value.Chunks.Should().ContainSingle().Which.Document.Should().Be(_open);
        named.IsFailure.Should().BeTrue("a document the caller may not read is not found");
    }

    [Fact]
    public async Task The_routes_of_the_secret_document__answer_not_found__and_the_list_leaves_it_out()
    {
        var failures = new List<string>();
        foreach (var path in new[] { $"/rag/v1/datasets/{_dataset}/documents/{_secret}", $"/rag/v1/datasets/{_dataset}/documents/{_secret}/chunks", $"/rag/v1/datasets/{_dataset}/documents/{_secret}/content", $"/rag/v1/documents/{_secret}" })
        {
            using var response = await _bob.SendAsync(HttpMethod.Get, path, workspace: _team);
            if (response.StatusCode != HttpStatusCode.NotFound)
            {
                failures.Add($"{path}: {(int)response.StatusCode}");
            }
        }

        using var listed = await _bob.SendAsync(HttpMethod.Get, $"/rag/v1/datasets/{_dataset}/documents", workspace: _team);
        using var owners = await _alice.SendAsync(HttpMethod.Get, $"/rag/v1/datasets/{_dataset}/documents/{_secret}", workspace: _team);

        failures.Should().BeEmpty();
        (await listed.Content.ReadAsStringAsync(Cancellation)).Should().NotContain(_secretName).And.Contain(_open.ToString());
        owners.StatusCode.Should().Be(HttpStatusCode.OK, "the workspace's owner reads every document");
    }

    private async Task<string> RetrieveAsync(Caller caller)
    {
        using var response = await caller.SendAsync(HttpMethod.Post, "/rag/v1/retrieval", new { question = "quokka", datasets = new[] { _dataset } }, _team);
        var body = await response.Content.ReadAsStringAsync(Cancellation);
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return body;
    }

    // The arguments of a tool by the names of its parameters; any other parameter keeps its default.
    private Dictionary<string, object?> Arguments(JsonElement schema, bool nameDocument)
    {
        var arguments = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (!schema.TryGetProperty("properties", out var properties))
        {
            return arguments;
        }

        foreach (var property in properties.EnumerateObject())
        {
            object? value = property.Name switch
            {
                "datasetId" => _dataset,
                "datasetIds" or "datasets" => new[] { _dataset },
                "documentId" or "document" or "doc_id" => _secret.ToString(),
                "documentIds" or "documents" => nameDocument ? new[] { _secret.ToString() } : null,
                "question" or "query" or "pattern" => "quokka",
                "queries" => new[] { "quokka" },
                _ => null,
            };
            if (value is not null)
            {
                arguments[property.Name] = value;
            }
        }

        return arguments;
    }

    private async Task<HttpResponseMessage> KeySendAsync(HttpMethod method, string path, object body)
    {
        using var client = _host.App.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        using var request = new HttpRequestMessage(method, path) { Content = System.Net.Http.Json.JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _bobKey);
        return await client.SendAsync(request, Cancellation);
    }

    // The echoing models: Prism Gateway's deployment connection echo, of the scripted provider (C2.3), as connection/model.
    private const string EchoChat = "echo/" + ScriptedModelProvider.ChatModel;

    private const string EchoEmbedding = "echo/" + ScriptedModelProvider.EmbeddingModel;

    private async Task<(DocumentId Id, string Name)> UploadAsync(string name, string text)
    {
        using var body = new MultipartFormDataContent();
        body.Add(new ByteArrayContent(System.Text.Encoding.UTF8.GetBytes(text)), "files", name);
        using var uploaded = await _alice.SendAsync(HttpMethod.Post, $"/rag/v1/datasets/{_dataset}/documents", body, _team);
        uploaded.StatusCode.Should().Be(HttpStatusCode.Created, await uploaded.Content.ReadAsStringAsync(Cancellation));
        return (DocumentId.Parse((await SecurityHost.ReadAsync<JsonElement>(uploaded)).EnumerateArray().Single().GetProperty("id").GetString()!), name);
    }

    // The secret document's source lets Alice read it, as a connector's permission metadata would say.
    private async Task RestrictAsync()
    {
        await using var scope = _host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(_team, _alice.User, WorkspaceRole.Owner);
        var set = await scope.ServiceProvider.GetRequiredService<IDocumentSink>().SetAccessAsync(DatasetId.Parse(_dataset), _secret, [$"user:{_alice.Email}"], Cancellation);
        set.IsSuccess.Should().BeTrue(set.IsFailure ? set.Error.Message : string.Empty);
        set.Value.Changed.Should().BeTrue();
    }

    // The index records of both documents, as the indexer writes them: the secret one with its principals.
    private async Task IndexAsync()
    {
        var search = _host.App.Services.GetRequiredService<ISearchIndexProvider>();
        await search.EnsureCollectionAsync(ChunkCollection.Spec(Dimensions), Cancellation);
        var embedder = new HashEmbeddingGenerator(Dimensions);
        var dataset = DatasetId.Parse(_dataset);
        IndexRecord Record(DocumentId document, string text, string[]? principals)
        {
            var fields = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [IndexFields.Kind] = "text",
                [IndexFields.Text] = text,
                [IndexFields.Title] = text,
                [IndexFields.Ordinal] = 0,
                [IndexFields.Available] = true,
                [IndexFields.Priority] = 0.0,
                [IndexFields.Language] = "en",
                [IndexFields.ChunkId] = $"{document}-0",
            };
            if (principals is not null)
            {
                fields[IndexFields.AclPrincipals] = principals;
            }

            return new IndexRecord { Id = $"{document}-r", Workspace = _team, Dataset = dataset, Document = document, Generation = 1, Fields = fields, Vector = embedder.Embed(text) };
        }

        await search.GetIndex(CollectionName.Chunks(Dimensions)).UpsertAsync(
            [Record(_open, _openText, null), Record(_secret, _secretText, DocumentAccess.Field([DocumentAccess.User(_alice.User)]))],
            Cancellation);

        // The documents' active generation is the one written, as ingestion would leave it.
        await _host.ScalarAsync<int>("UPDATE documents SET active_generation = 1, status = 'succeeded' WHERE id = ANY(@ids) RETURNING 1", ("ids", new[] { _open.Value, _secret.Value }));
    }
}
