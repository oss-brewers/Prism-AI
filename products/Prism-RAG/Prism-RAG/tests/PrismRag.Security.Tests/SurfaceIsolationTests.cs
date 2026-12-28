using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.AspNetCore.TestHost;
using ModelContextProtocol.Client;
using PrismRag.Access.Contracts;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.Security.Tests;

/// <summary>
/// Isolation on the surfaces beside the resource routes (threat T1, WP-9.10): every tool of the MCP server, the retrieval
/// tools as routes, the answer route, a template test, the attribution of citations, the external retrieval API and the
/// older root of the reference host, each asked by a key of tenant A for tenant B's datasets, documents, templates and
/// skills, answer nothing of B. Assistants, agents, the OpenAI-compatible API, the protocol adapters and public embeds left
/// with the carve-out (C3); the gateway's tenant connections are Prism Gateway's, whose conformance kit isolates them.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed partial class SurfaceIsolationTests(PostgresFixture server) : IAsyncLifetime
{

    private SecurityHost _host = null!;
    private Caller _alice = null!;
    private TenantId _alpha;
    private string _aliceKey = string.Empty;
    private readonly Dictionary<string, string> _bravo = new(StringComparer.Ordinal);
    private readonly List<string> _secrets = [];

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await SecurityHost.StartAsync(server);
        _alice = await _host.SignUpAsync("alice");
        var bob = await _host.SignUpAsync("bob");
        _alpha = await SecurityHost.TeamAsync(_alice, "Alpha");
        var bravo = await SecurityHost.TeamAsync(bob, $"Bravo-{IdFactory.System.NewGuid():N}");
        _aliceKey = (await SecurityHost.ReadAsync<CreatedApiKeyResponse>(await _alice.SendAsync(HttpMethod.Post, "/rag/v1/api-keys", new CreateApiKeyRequest("surfaces", ["datasets:read", "datasets:write", "agents:run"]), _alpha))).Secret;

        var (dataset, document, documentName) = await DocumentSeeds.UploadAsync(bob, bravo);
        var datasetName = (await SecurityHost.ReadAsync<JsonElement>(await bob.SendAsync(HttpMethod.Get, $"/rag/v1/datasets/{dataset}", workspace: bravo))).GetProperty("name").GetString()!;
        var template = TemplateSeeds.Name("surface");
        var templateDescription = $"template-{IdFactory.System.NewGuid():N}";
        await TemplateSeeds.PublishAsync(bob, bravo, template, templateDescription, notes: null);
        var skillDescription = $"Skill description {IdFactory.System.NewGuid():N}";
        await SkillSeeds.PutAsync(bob, bravo, template, skillDescription, "first", "references/terms.md");
        _bravo["workspaceId"] = bravo.ToString();
        _bravo["datasetId"] = dataset;
        _bravo["documentId"] = document;
        _bravo["template"] = template;
        _secrets.AddRange([datasetName, documentName, $"content {documentName}", templateDescription, skillDescription]);
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Every_mcp_tool__asked_for_another_tenants_resources__answers_nothing_of_them()
    {
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri("https://localhost/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
                AdditionalHeaders = new Dictionary<string, string> { ["Authorization"] = $"Bearer {_aliceKey}" },
            },
            _host.App.GetTestClient(),
            ownsHttpClient: true);
        await using var client = await McpClient.CreateAsync(transport, cancellationToken: Cancellation);
        var tools = await client.ListToolsAsync(cancellationToken: Cancellation);
        var failures = new List<string>();

        tools.Should().NotBeEmpty();
        foreach (var tool in tools)
        {
            var arguments = Arguments(tool.JsonSchema);
            var answer = JsonSerializer.Serialize(await client.CallToolAsync(tool.Name, arguments, cancellationToken: Cancellation));
            failures.AddRange(_secrets.Where(secret => answer.Contains(secret, StringComparison.OrdinalIgnoreCase)).Select(secret => $"{tool.Name}: the answer holds '{secret}'"));
        }

        failures.Should().BeEmpty();
    }

    [Fact]
    public async Task The_retrieval_tools_answers_and_citations__reach_nothing_of_another_tenant()
    {
        var datasets = new[] { _bravo["datasetId"] };
        var document = _bravo["documentId"];
        var requests = new (string Path, object Body)[]
        {
            ("/rag/v1/retrieval", new { question = "content", datasets }),
            ("/rag/v1/answers", new { question = "content", datasets, stream = false }),
            ("/rag/v1/tools/grep-chunks", new { datasets, pattern = "content" }),
            ("/rag/v1/tools/search-keyword-chunks", new { datasets, queries = new[] { "content" } }),
            ("/rag/v1/tools/search-semantic-chunks", new { datasets, queries = new[] { "content" } }),
            ("/rag/v1/tools/read-chunks", new { datasets, document, neighbours = 2 }),
            ("/rag/v1/tools/navigate-structure", new { datasets, document }),
            ("/rag/v1/tools/navigate-tree", new { datasets, query = "content" }),
            ("/rag/v1/tools/graph-neighbours", new { datasets, entity = "content" }),
            ("/rag/v1/tools/search-metadata", new { datasets, conditions = new[] { new { key = "name", @operator = "contains", value = "seeded" } } }),
            ("/rag/v1/citations:attribute", new { text = "It says so [ID:1].", sources = new[] { new { id = 1, @ref = $"{datasets[0]}:{document}:0" } } }),
        };

        foreach (var (path, body) in requests)
        {
            using var response = await SendAsync(HttpMethod.Post, path, body);
            await ExpectNothingOfBravoAsync(response);
        }
    }

    [Fact]
    public async Task A_template_test__and_the_template_and_skill_routes__find_nothing_of_another_tenant()
    {
        var template = _bravo["template"];
        using var tested = await SendAsync(HttpMethod.Post, "/rag/v1/templates:test", new { template = new { reference = template, kind = "ingestion" }, sample = new { text = "content" } });
        using var read = await SendAsync(HttpMethod.Get, $"/rag/v1/templates/ingestion/{template}");
        using var usage = await SendAsync(HttpMethod.Get, $"/rag/v1/templates/ingestion/{template}/usage");
        using var listed = await SendAsync(HttpMethod.Get, "/rag/v1/templates");
        using var skills = await SendAsync(HttpMethod.Get, $"/rag/v1/skills?q={template}");
        using var pinned = await SendAsync(HttpMethod.Post, "/rag/v1/datasets", new { name = $"pins-{IdFactory.System.NewGuid():N}", templates = new[] { template } });

        foreach (var response in new[] { tested, read, usage, pinned })
        {
            response.IsSuccessStatusCode.Should().BeFalse($"{response.RequestMessage!.Method} {response.RequestMessage.RequestUri} names another tenant's template");
        }

        foreach (var response in new[] { tested, read, usage, listed, skills, pinned })
        {
            await ExpectNothingOfBravoAsync(response);
        }
    }

    [Fact]
    public async Task The_older_root__reaches_nothing_of_another_tenant()
    {
        // The reference host answers /api/v1 as /rag/v1 (C6.6): the rewrite comes before routing, so isolation holds there too.
        using var dataset = await SendAsync(HttpMethod.Get, $"/api/v1/datasets/{_bravo["datasetId"]}");
        using var document = await SendAsync(HttpMethod.Get, $"/api/v1/documents/{_bravo["documentId"]}");
        using var retrieval = await SendAsync(HttpMethod.Post, "/api/v1/retrieval", new { question = "content", datasets = new[] { _bravo["datasetId"] } });

        dataset.StatusCode.Should().Be(HttpStatusCode.NotFound);
        document.StatusCode.Should().Be(HttpStatusCode.NotFound);
        foreach (var response in new[] { dataset, document, retrieval })
        {
            await ExpectNothingOfBravoAsync(response);
        }
    }

    [Fact]
    public async Task The_external_retrieval_api__finds_no_knowledge_of_another_tenant()
    {
        using var response = await SendAsync(HttpMethod.Post, "/rag/v1/external/retrieval", new { knowledge_id = _bravo["datasetId"], query = "content", retrieval_setting = new { top_k = 5, score_threshold = 0.0 } });

        response.IsSuccessStatusCode.Should().BeFalse();
        await ExpectNothingOfBravoAsync(response);
    }

    // The arguments of a tool, by the names of its parameters: another workspace's ids where it takes ids, words elsewhere.
    private Dictionary<string, object?> Arguments(JsonElement schema)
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
                "datasetId" => _bravo["datasetId"],
                "datasetIds" => new[] { _bravo["datasetId"] },
                "documentId" => _bravo["documentId"],
                "documentIds" => new[] { _bravo["documentId"] },
                "question" or "query" or "pattern" or "entity" or "name" or "text" => "content",
                "queries" => new[] { "content" },
                "datasets" => new[] { _bravo["datasetId"] },
                "document" => _bravo["documentId"],
                "documents" => new[] { _bravo["documentId"] },
                _ => null,
            };
            if (value is not null)
            {
                arguments[property.Name] = value;
            }
        }

        return arguments;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, object? body = null)
    {
        using var client = _host.App.GetTestClient();
        client.BaseAddress = new Uri("https://localhost");
        using var request = new HttpRequestMessage(method, path) { Content = body is null ? null : System.Net.Http.Json.JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _aliceKey);
        return await client.SendAsync(request, Cancellation);
    }

    private async Task ExpectNothingOfBravoAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync(Cancellation);
        // An id the caller sent may be echoed in a refusal; a name, a text or anything else of B may not.
        _secrets.Where(secret => body.Contains(secret, StringComparison.OrdinalIgnoreCase)).Should().BeEmpty($"{response.RequestMessage!.RequestUri} must say nothing of another tenant");
    }
}
