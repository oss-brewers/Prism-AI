using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Npgsql;
using PrismRag.Abstractions.Search;
using PrismRag.Client;
using PrismRag.Server.Mcp;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Api.Tests.Mcp;

/// <summary>
/// The API host with two team workspaces, each with a dataset, a document and its chunks in the host's in-memory search
/// store, and an API key of the first team with the scope <c>datasets:read</c>.
/// </summary>
public sealed class McpHost : IAsyncLifetime
{
    public const string Email = "mcp-owner@example.com";

    private const int Dimensions = 64;

    private static readonly Lazy<Task<PostgresFixture>> _server = new(async () =>
    {
        var server = new PostgresFixture();
        await server.InitializeAsync().ConfigureAwait(false);
        return server;
    });

    private ApiTestHost? _host;

    public ApiTestHost Host => _host ?? throw new InvalidOperationException("The host was not started.");

    public McpTeam First { get; private set; } = new(string.Empty, string.Empty, string.Empty, string.Empty);

    public McpTeam Second { get; private set; } = new(string.Empty, string.Empty, string.Empty, string.Empty);

    public static string Model => $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}";

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(await _server.Value, new ApiTestHostOptions
        {
            Settings = new Dictionary<string, string?> { ["Prism:Rag:Plugins:Load:Enabled:1"] = "analysis.standard" },
            Plugins = [typeof(PrismRag.Plugins.Analysis.Standard.AnalysisStandardPlugin).Assembly],
        }, TestContext.Current.CancellationToken);
        Host.Identities.Register(Email, platformAdmin: true);

        await Host.App.Services.GetRequiredService<ISearchIndexProvider>().EnsureCollectionAsync(ChunkCollection.Spec(Dimensions), TestContext.Current.CancellationToken);
        First = await TeamAsync("First team", "Handbook", [("leave", "Annual leave is twenty-five days."), ("travel", "Travel is booked through the desk."), ("expenses", "Expenses are paid monthly.")]);
        Second = await TeamAsync("Second team", "Secrets", [("secret", "The second team's plans for annual leave.")]);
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

    public Task<PrismRagClient> OwnerAsync(string? workspace)
    {
        var client = Connect(Email);
        client.Workspace = workspace;
        return Task.FromResult(client);
    }

    /// <summary>A key of a team with the scopes given.</summary>
    public async Task<string> KeyAsync(McpTeam team, params string[] scopes)
    {
        using var owner = await OwnerAsync(team.Workspace);
        var (status, key) = await SendAsync(owner, HttpMethod.Post, "api/v1/api-keys", new { name = $"mcp {IdFactory.System.NewGuid():N}", scopes });
        status.Should().Be(HttpStatusCode.Created, key.ToString());
        return key.GetProperty("secret").GetString()!;
    }

    /// <summary>An MCP client of the server, signed in with a key.</summary>
    public Task<McpClient> ClientAsync(string key)
    {
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(Host.Address, "mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {key}" },
            },
            Host.App.GetTestClient(),
            ownsHttpClient: true);
        return McpClient.CreateAsync(transport, cancellationToken: TestContext.Current.CancellationToken);
    }

    /// <summary>The JSON-RPC <c>initialize</c> request, posted as a client would, with the key given if any.</summary>
    public async Task<HttpStatusCode> InitializeStatusAsync(string? key)
    {
        using var http = Host.App.GetTestClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Host.Address, "mcp"))
        {
            Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "initialize", @params = new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "test", version = "1" } } }),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));
        if (key is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        }

        using var response = await http.SendAsync(request, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    public static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (response.StatusCode, text.Length == 0 ? default : JsonElement.Parse(text).Clone());
    }

    // A team workspace with the scripted embedding model, a dataset, a document uploaded to it whose first generation is
    // active, and that generation's chunks in reading order.
    private async Task<McpTeam> TeamAsync(string name, string datasetName, IReadOnlyList<(string Id, string Text)> chunks)
    {
        using var owner = await OwnerAsync(workspace: null);
        var team = Host.Identities.CreateTenant(Host.Identities[Email]);
        owner.Workspace = team;
        var (_, dataset) = await SendAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = datasetName });
        var datasetId = dataset.GetProperty("id").GetString()!;

        using var form = new MultipartFormDataContent();
        using var file = new ByteArrayContent(Encoding.UTF8.GetBytes(string.Join("\n", chunks.Select(chunk => chunk.Text))));
        file.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        form.Add(file, "files", $"{datasetName}.txt");
        using var upload = await owner.Http.PostAsync(new Uri($"api/v1/datasets/{datasetId}/documents", UriKind.Relative), form, TestContext.Current.CancellationToken);
        var uploaded = JsonElement.Parse(await upload.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        upload.StatusCode.Should().Be(HttpStatusCode.Created, uploaded.ToString());
        var documentId = uploaded[0].GetProperty("id").GetString()!;
        await using (var connection = new NpgsqlConnection(Host.Database))
        {
            await connection.OpenAsync(TestContext.Current.CancellationToken);
            await using var command = new NpgsqlCommand($"UPDATE documents SET active_generation = 1 WHERE id = '{DocumentId.Parse(documentId).Value}'", connection);
            await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }

        using var embeddings = new HashEmbeddingGenerator(Dimensions);
        var records = chunks.Select((chunk, ordinal) => new IndexRecord
        {
            Id = $"{chunk.Id}-{team}",
            Workspace = TenantId.Parse(team),
            Dataset = DatasetId.Parse(datasetId),
            Document = DocumentId.Parse(documentId),
            Generation = 1,
            Fields = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                [IndexFields.Text] = chunk.Text,
                [IndexFields.Kind] = "text",
                [IndexFields.Available] = true,
                [IndexFields.Ordinal] = ordinal,
                [IndexFields.Pages] = new[] { 1 },
                [IndexFields.HeadingPath] = new[] { "Policies" },
            },
            Vector = embeddings.Embed(chunk.Text),
        }).ToList();
        await Host.App.Services.GetRequiredService<ISearchIndexProvider>().GetIndex(CollectionName.Chunks(Dimensions)).UpsertAsync(records, TestContext.Current.CancellationToken);
        return new McpTeam(team, datasetId, documentId, $"{datasetName}.txt");
    }

}

/// <summary>A team workspace of the MCP host, its dataset and its document.</summary>
public sealed record McpTeam(string Workspace, string Dataset, string Document, string DocumentName);

/// <summary>The MCP server (WP-8.8, FR-API-020): its tools over Streamable HTTP with an API key, as an MCP client sees them.</summary>
[Trait("Category", "Component")]
public sealed class McpServerTests(McpHost host) : IClassFixture<McpHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static JsonElement Json(CallToolResult result) =>
        JsonElement.Parse(result.Content.OfType<TextContentBlock>().Single().Text).Clone();

    private static Dictionary<string, object?> Arguments(params (string Name, object? Value)[] arguments) =>
        arguments.ToDictionary(argument => argument.Name, argument => argument.Value, StringComparer.Ordinal);

    [Fact]
    public async Task A_client__initialises__and_lists_the_tools__every_one_read_only_but_write_memory()
    {
        await using var client = await host.ClientAsync(await host.KeyAsync(host.First, "datasets:read"));

        var tools = await client.ListToolsAsync(cancellationToken: Cancellation);

        client.ServerInfo!.Name.Should().Be(McpServer.Name);
        tools.Select(tool => tool.Name).Should().BeEquivalentTo(
            "list_datasets", "list_documents", "retrieve", "read_chunks", "search_metadata",
            "grep_chunks", "search_keyword_chunks", "search_semantic_chunks", "navigate_tree", "navigate_structure", "graph_neighbours",
            "answer", "search_memory", "write_memory", "list_skills", "read_skill");
        tools.Where(tool => tool.Name != "write_memory").Should().OnlyContain(tool => tool.ProtocolTool.Annotations!.ReadOnlyHint == true);
        tools.Single(tool => tool.Name == "write_memory").ProtocolTool.Annotations!.ReadOnlyHint.Should().BeFalse();
    }

    [Fact]
    public async Task The_datasets_and_documents__are_listed_with_their_status()
    {
        await using var client = await host.ClientAsync(await host.KeyAsync(host.First, "datasets:read"));

        var datasets = Json(await client.CallToolAsync("list_datasets", Arguments(), cancellationToken: Cancellation));
        var documents = Json(await client.CallToolAsync("list_documents", Arguments(("datasetId", host.First.Dataset)), cancellationToken: Cancellation));
        var named = Json(await client.CallToolAsync("list_datasets", Arguments(("name", "nothing like it")), cancellationToken: Cancellation));
        var badStatus = await client.CallToolAsync("list_documents", Arguments(("datasetId", host.First.Dataset), ("status", "sideways")), cancellationToken: Cancellation);
        var notAnId = await client.CallToolAsync("list_documents", Arguments(("datasetId", "not-an-id")), cancellationToken: Cancellation);

        datasets.GetProperty("items").EnumerateArray().Select(dataset => dataset.GetProperty("id").GetString()).Should().Equal(host.First.Dataset);
        var document = documents.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        (document.GetProperty("id").GetString(), document.GetProperty("name").GetString(), document.GetProperty("status").GetString()).Should().Be((host.First.Document, host.First.DocumentName, "pending"));
        named.GetProperty("items").GetArrayLength().Should().Be(0);
        badStatus.IsError.Should().BeTrue();
        badStatus.Content.OfType<TextContentBlock>().Single().Text.Should().Contain("status");
        notAnId.IsError.Should().BeTrue();
    }

    [Fact]
    public async Task Retrieve__gives_ranked_chunks_with_their_sources()
    {
        await using var client = await host.ClientAsync(await host.KeyAsync(host.First, "datasets:read"));

        var result = await client.CallToolAsync("retrieve", Arguments(("question", "How many days of annual leave?"), ("datasetIds", new[] { host.First.Dataset }), ("topN", 2), ("similarityThreshold", 0.0)), cancellationToken: Cancellation);
        var chunks = Json(result);

        result.IsError.Should().NotBe(true);
        chunks.GetArrayLength().Should().BeInRange(1, 2);
        var best = chunks[0];
        (best.GetProperty("id").GetString(), best.GetProperty("documentId").GetString(), best.GetProperty("documentName").GetString(), best.GetProperty("datasetId").GetString())
            .Should().Be(($"leave-{host.First.Workspace}", host.First.Document, host.First.DocumentName, host.First.Dataset));
        best.GetProperty("score").GetDouble().Should().BePositive();
        chunks.EnumerateArray().Select(chunk => chunk.GetProperty("score").GetDouble()).Should().BeInDescendingOrder();
    }

    [Fact]
    public async Task Read_chunks__gives_chunks_in_reading_order_with_their_neighbours__by_id_or_by_range()
    {
        await using var client = await host.ClientAsync(await host.KeyAsync(host.First, "datasets:read"));

        var named = Json(await client.CallToolAsync("read_chunks", Arguments(("documentId", host.First.Document), ("chunkIds", new[] { $"travel-{host.First.Workspace}" }), ("neighbours", 1)), cancellationToken: Cancellation));
        var range = Json(await client.CallToolAsync("read_chunks", Arguments(("documentId", host.First.Document), ("offset", 1), ("count", 2)), cancellationToken: Cancellation));

        named.GetProperty("total").GetInt32().Should().Be(3);
        named.GetProperty("chunks").EnumerateArray().Select(chunk => (chunk.GetProperty("ordinal").GetInt32(), chunk.GetProperty("text").GetString()))
            .Should().Equal((0, "Annual leave is twenty-five days."), (1, "Travel is booked through the desk."), (2, "Expenses are paid monthly."));
        range.GetProperty("chunks").EnumerateArray().Select(chunk => chunk.GetProperty("ordinal").GetInt32()).Should().Equal(1, 2);
    }

    [Fact]
    public async Task A_search_of_metadata__or_a_question_with_conditions__that_are_not_valid__is_an_error_the_client_reads()
    {
        await using var client = await host.ClientAsync(await host.KeyAsync(host.First, "datasets:read"));

        var unknownField = await client.CallToolAsync("search_metadata", Arguments(("datasetIds", new[] { host.First.Dataset }), ("conditions", new[] { new { key = "colour", @operator = "=", value = "red" } })), cancellationToken: Cancellation);
        var badOperator = await client.CallToolAsync("retrieve", Arguments(("question", "leave"), ("datasetIds", new[] { host.First.Dataset }), ("metadataConditions", new[] { new { key = "year", @operator = "between" } })), cancellationToken: Cancellation);
        var noDataset = await client.CallToolAsync("retrieve", Arguments(("question", "leave"), ("datasetIds", Array.Empty<string>())), cancellationToken: Cancellation);

        unknownField.IsError.Should().BeTrue();
        unknownField.Content.OfType<TextContentBlock>().Single().Text.Should().Contain("colour");
        badOperator.IsError.Should().BeTrue();
        noDataset.IsError.Should().BeTrue();
    }

    [Fact]
    public async Task A_request_without_a_key__is_401__and_a_key_without_datasets_read__is_403()
    {
        (await host.InitializeStatusAsync(key: null)).Should().Be(HttpStatusCode.Unauthorized);
        (await host.InitializeStatusAsync(await host.KeyAsync(host.First, "agents:run"))).Should().Be(HttpStatusCode.Forbidden);
        (await host.InitializeStatusAsync(await host.KeyAsync(host.First, "datasets:read"))).Should().Be(HttpStatusCode.OK);
    }
}

/// <summary>The published toolset as MCP tools (C5.7, <c>McpToolsTests</c>; L10, section 6).</summary>
[Trait("Category", "Component")]
public sealed class McpToolsTests(McpHost host) : IClassFixture<McpHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static Dictionary<string, object?> Arguments(params (string Name, object? Value)[] arguments) =>
        arguments.ToDictionary(argument => argument.Name, argument => argument.Value, StringComparer.Ordinal);

    private static string Text(CallToolResult result) => result.Content.OfType<TextContentBlock>().Single().Text;

    [Fact]
    public async Task Grep_and_keyword_search__give_passages_with_handles__structured__and_as_source_blocks_for_a_model()
    {
        await using var client = await host.ClientAsync(await host.KeyAsync(host.First, "datasets:read"));

        var grep = await client.CallToolAsync("grep_chunks", Arguments(("datasetIds", new[] { host.First.Dataset }), ("pattern", "twenty-five")), cancellationToken: Cancellation);
        var keyword = await client.CallToolAsync("search_keyword_chunks", Arguments(("datasetIds", new[] { host.First.Dataset }), ("queries", new[] { "travel desk" })), cancellationToken: Cancellation);
        var tooMany = await client.CallToolAsync("search_keyword_chunks", Arguments(("datasetIds", new[] { host.First.Dataset }), ("queries", new[] { "a", "b", "c", "d", "e", "f" })), cancellationToken: Cancellation);

        grep.IsError.Should().NotBe(true, Text(grep));
        var item = grep.StructuredContent!.Value.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        item.GetProperty("chunkId").GetString().Should().Be($"leave-{host.First.Workspace}");
        item.GetProperty("ref").GetString().Should().NotBeNullOrEmpty();
        Text(grep).Should().StartWith("The sources below are reference material").And.Contain("<source ref=\"").And.Contain($"document=\"{host.First.Document}\"");
        keyword.StructuredContent!.Value.GetProperty("items")[0].GetProperty("chunkId").GetString().Should().Be($"travel-{host.First.Workspace}");
        tooMany.IsError.Should().BeTrue();
    }

    [Fact]
    public async Task The_graph_without_a_compiled_graph__and_write_memory_without_the_permission__are_errors_the_client_reads()
    {
        await using var client = await host.ClientAsync(await host.KeyAsync(host.First, "datasets:read"));

        var navigate = await client.CallToolAsync("graph_neighbours", Arguments(("datasetIds", new[] { host.First.Dataset }), ("entity", "leave")), cancellationToken: Cancellation);
        var tree = await client.CallToolAsync("navigate_tree", Arguments(("datasetIds", new[] { host.First.Dataset }), ("query", "leave")), cancellationToken: Cancellation);
        var write = await client.CallToolAsync("write_memory", Arguments(("memoryId", Guid.CreateVersion7().ToString()), ("messages", new[] { new { role = "user", content = "Remember this." } })), cancellationToken: Cancellation);
        var other = await client.CallToolAsync("grep_chunks", Arguments(("datasetIds", new[] { host.Second.Dataset }), ("pattern", "secret")), cancellationToken: Cancellation);

        navigate.IsError.Should().BeTrue();
        Text(navigate).Should().Contain("compiled graph");
        tree.IsError.Should().NotBe(true, "a dataset with nothing compiled navigates to no document");
        Text(tree).Should().Be("No document's structure matches.");
        write.IsError.Should().BeTrue();
        other.IsError.Should().BeTrue();
        Text(other).Should().Contain("No such dataset").And.NotContain("secret");
    }

    [Fact]
    public async Task List_skills__gives_the_built_in_ones__and_read_skill__a_skill_s_instructions()
    {
        await using var client = await host.ClientAsync(await host.KeyAsync(host.First, "datasets:read"));

        var listed = await client.CallToolAsync("list_skills", Arguments(("query", "summary")), cancellationToken: Cancellation);
        var read = await client.CallToolAsync("read_skill", Arguments(("reference", "builtin/community-report")), cancellationToken: Cancellation);

        listed.IsError.Should().NotBe(true, Text(listed));
        read.IsError.Should().NotBe(true, Text(read));
        Text(read).Should().Contain("community");
    }
}

/// <summary>The retrieval toolset as routes (C5.7, <c>ToolRoutesTests</c>; L10, section 5).</summary>
[Trait("Category", "Component")]
public sealed class ToolRoutesTests(McpHost host) : IClassFixture<McpHost>
{
    [Fact]
    public async Task Each_tool_route__answers_items_with_handles__within_its_limits__over_datasets_the_caller_may_read()
    {
        using var owner = await host.OwnerAsync(host.First.Workspace);

        var (grepStatus, grep) = await McpHost.SendAsync(owner, HttpMethod.Post, "api/v1/tools/grep-chunks", new { datasets = new[] { host.First.Dataset }, pattern = "Travel" });
        var (readStatus, read) = await McpHost.SendAsync(owner, HttpMethod.Post, "api/v1/tools/read-chunks", new { datasets = new[] { host.First.Dataset }, document = host.First.Document, chunks = new[] { $"travel-{host.First.Workspace}" }, neighbours = 1 });
        var (tooManyStatus, _) = await McpHost.SendAsync(owner, HttpMethod.Post, "api/v1/tools/search-semantic-chunks", new { datasets = new[] { host.First.Dataset }, queries = new[] { "a", "b", "c", "d", "e", "f" } });
        var (otherStatus, _) = await McpHost.SendAsync(owner, HttpMethod.Post, "api/v1/tools/grep-chunks", new { datasets = new[] { host.Second.Dataset }, pattern = "secret" });
        var (navigateStatus, navigate) = await McpHost.SendAsync(owner, HttpMethod.Post, "api/v1/tools/graph-neighbours", new { datasets = new[] { host.First.Dataset }, entity = "leave" });
        var (metadataStatus, metadata) = await McpHost.SendAsync(owner, HttpMethod.Post, "api/v1/tools/search-metadata", new { datasets = new[] { host.First.Dataset }, conditions = new[] { new { key = "year", @operator = "is empty" } } });
        var (noConditionStatus, _) = await McpHost.SendAsync(owner, HttpMethod.Post, "api/v1/tools/search-metadata", new { datasets = new[] { host.First.Dataset }, conditions = Array.Empty<object>() });

        grepStatus.Should().Be(HttpStatusCode.OK, grep.ToString());
        var hit = grep.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
        (hit.GetProperty("chunkId").GetString(), hit.GetProperty("document").GetString()).Should().Be(($"travel-{host.First.Workspace}", host.First.Document));
        hit.GetProperty("ref").GetString().Should().NotBeNullOrEmpty();
        readStatus.Should().Be(HttpStatusCode.OK, read.ToString());
        read.GetProperty("items").GetArrayLength().Should().Be(3);
        read.GetProperty("documentChunksTotal").GetInt32().Should().Be(3);
        tooManyStatus.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity);
        otherStatus.Should().Be(HttpStatusCode.NotFound);
        metadataStatus.Should().Be(HttpStatusCode.BadRequest, "the fixture's documents have no metadata field year");
        metadata.GetProperty("detail").GetString().Should().Contain("year");
        noConditionStatus.Should().BeOneOf(HttpStatusCode.BadRequest, HttpStatusCode.UnprocessableEntity);
        navigateStatus.Should().Be(HttpStatusCode.Conflict, navigate.ToString());
        navigate.GetProperty("code").GetString().Should().Be("tool.unavailable");
    }
}

/// <summary>The MCP server's tools never answer with another workspace's data (WP-8.8): its ids are as unknown ones.</summary>
[Trait("Category", "Security")]
public sealed class McpIsolationTests(McpHost host) : IClassFixture<McpHost>
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Another_workspace_s_datasets_and_documents__are_not_found__and_are_not_listed()
    {
        await using var client = await host.ClientAsync(await host.KeyAsync(host.First, "datasets:read"));
        var other = host.Second;
        Dictionary<string, object?> Arguments(params (string Name, object? Value)[] arguments) => arguments.ToDictionary(argument => argument.Name, argument => argument.Value, StringComparer.Ordinal);

        var listed = await client.CallToolAsync("list_datasets", Arguments(), cancellationToken: Cancellation);
        var documents = await client.CallToolAsync("list_documents", Arguments(("datasetId", other.Dataset)), cancellationToken: Cancellation);
        var retrieved = await client.CallToolAsync("retrieve", Arguments(("question", "annual leave"), ("datasetIds", new[] { other.Dataset })), cancellationToken: Cancellation);
        var mixed = await client.CallToolAsync("retrieve", Arguments(("question", "annual leave"), ("datasetIds", new[] { host.First.Dataset, other.Dataset })), cancellationToken: Cancellation);
        var read = await client.CallToolAsync("read_chunks", Arguments(("documentId", other.Document), ("chunkIds", new[] { $"secret-{other.Workspace}" })), cancellationToken: Cancellation);
        var searched = await client.CallToolAsync("search_metadata", Arguments(("datasetIds", new[] { other.Dataset }), ("conditions", new[] { new { key = "year", @operator = "is empty" } })), cancellationToken: Cancellation);
        var unknown = await client.CallToolAsync("read_chunks", Arguments(("documentId", DocumentId.New().ToString())), cancellationToken: Cancellation);

        listed.Content.OfType<TextContentBlock>().Single().Text.Should().NotContain(other.Dataset);
        foreach (var result in new[] { documents, retrieved, mixed, read, searched, unknown })
        {
            result.IsError.Should().BeTrue();
            var text = result.Content.OfType<TextContentBlock>().Single().Text;
            text.Should().Contain("No such dataset or document exists");
            text.Should().NotContain("second team", "nothing of the other workspace is told");
        }
    }
}
