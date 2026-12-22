using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using ModelContextProtocol.Client;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;

namespace PrismRag.Security.Tests;

/// <summary>
/// Isolation on the surfaces beside the REST routes (threat T1, WP-9.10): every tool of the MCP server, the
/// OpenAI-compatible API with its Responses-style endpoint, the protocol adapters (WP-10.6), the external retrieval API
/// and every public path an embed token opens, each asked by a key or token of workspace A for workspace B's resources,
/// answer nothing of B.
/// </summary>
[Collection(SecurityDatabaseCollection.Name)]
public sealed partial class SurfaceIsolationTests(PostgresFixture server) : IAsyncLifetime
{
    private const string Shop = "https://shop.example.com";

    private SecurityHost _host = null!;
    private Caller _alice = null!;
    private WorkspaceId _alpha;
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
        _aliceKey = (await SecurityHost.ReadAsync<CreatedApiKeyResponse>(await _alice.SendAsync(HttpMethod.Post, "/api/v1/api-keys", new CreateApiKeyRequest("surfaces", ["datasets:read", "datasets:write", "chat:use", "agents:run"]), _alpha))).Secret;

        var (dataset, document, documentName) = await DocumentSeeds.UploadAsync(bob, bravo);
        var (assistant, assistantName) = await ConversationSeeds.AssistantAsync(bob, bravo);
        var (agent, agentName) = await AgentSeeds.AgentAsync(bob, bravo, "workspace");
        var (instance, instanceName) = await ModelSeeds.InstanceAsync(bob, bravo);
        var datasetName = (await SecurityHost.ReadAsync<JsonElement>(await bob.SendAsync(HttpMethod.Get, $"/api/v1/datasets/{dataset}", workspace: bravo))).GetProperty("name").GetString()!;
        _bravo["workspaceId"] = bravo.ToString();
        _bravo["datasetId"] = dataset;
        _bravo["documentId"] = document;
        _bravo["assistantId"] = assistant;
        _bravo["agentId"] = agent;
        _bravo["instanceId"] = instance.ToString();
        _secrets.AddRange([datasetName, documentName, assistantName, agentName, instanceName, $"content {documentName}"]);
    }

    public async ValueTask DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Every_mcp_tool__asked_for_another_workspaces_resources__answers_nothing_of_them()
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
    public async Task The_openai_compatible_api__names_and_reaches_nothing_of_another_workspace()
    {
        using var models = await SendAsync(HttpMethod.Get, "/openai/v1/models");
        using var assistant = await SendAsync(HttpMethod.Post, "/openai/v1/chat/completions", new { model = $"assistant/{_bravo["assistantId"]}", messages = new[] { new { role = "user", content = "Tell me what you know." } } });
        using var agent = await SendAsync(HttpMethod.Post, "/openai/v1/chat/completions", new { model = $"agent/{_bravo["agentId"]}", messages = new[] { new { role = "user", content = "Run." } } });
        using var embeddings = await SendAsync(HttpMethod.Post, "/openai/v1/embeddings", new { model = $"{ScriptedModelProvider.EmbeddingModel}@{_bravo["instanceId"]}@{ScriptedModelProvider.ProviderId}", input = "text" });

        models.StatusCode.Should().Be(HttpStatusCode.OK);
        foreach (var response in new[] { assistant, agent, embeddings })
        {
            response.IsSuccessStatusCode.Should().BeFalse($"{response.RequestMessage!.RequestUri} for another workspace's model");
        }

        foreach (var response in new[] { models, assistant, agent, embeddings })
        {
            await ExpectNothingOfBravoAsync(response);
        }
    }

    [Fact]
    public async Task The_protocol_adapters__name_and_reach_nothing_of_another_workspace()
    {
        var agent = _bravo["agentId"];
        using var card = await SendAsync(HttpMethod.Get, $"/api/v1/agents/{agent}/a2a/.well-known/agent-card.json");
        using var a2a = await SendAsync(HttpMethod.Post, $"/api/v1/agents/{agent}/a2a", new
        {
            jsonrpc = "2.0",
            id = 1,
            method = "SendMessage",
            @params = new { message = new { messageId = "m1", role = "ROLE_USER", parts = new[] { new { text = "Tell me what you know." } } } },
        });
        using var agui = await SendAsync(HttpMethod.Post, $"/api/v1/agents/{agent}/ag-ui", new { threadId = "t1", runId = "r1", messages = new[] { new { id = "m1", role = "user", content = "Tell me what you know." } }, tools = Array.Empty<object>(), context = Array.Empty<object>(), state = new { }, forwardedProps = new { } });
        using var responses = await SendAsync(HttpMethod.Post, "/openai/v1/responses", new { model = $"agent/{agent}", input = "Tell me what you know." });

        foreach (var response in new[] { card, a2a, agui, responses })
        {
            response.IsSuccessStatusCode.Should().BeFalse($"{response.RequestMessage!.RequestUri} for another workspace's agent");
            await ExpectNothingOfBravoAsync(response);
        }
    }

    [Fact]
    public async Task The_external_retrieval_api__finds_no_knowledge_of_another_workspace()
    {
        using var response = await SendAsync(HttpMethod.Post, "/api/v1/external/retrieval", new { knowledge_id = _bravo["datasetId"], query = "content", retrieval_setting = new { top_k = 5, score_threshold = 0.0 } });

        response.IsSuccessStatusCode.Should().BeFalse();
        await ExpectNothingOfBravoAsync(response);
    }

    [Fact]
    public async Task Every_public_path__opened_by_a_token_of_another_workspace__answers_nothing()
    {
        var (assistant, _) = await ConversationSeeds.AssistantAsync(_alice, _alpha);
        var token = await EmbedTokenAsync("assistant", assistant);
        var routes = _host.Routes.Where(route => route.Pattern.StartsWith("/api/v1/public/", StringComparison.Ordinal)).ToList();
        var failures = new List<string>();

        routes.Should().NotBeEmpty();
        foreach (var route in routes)
        {
            foreach (var method in route.Methods)
            {
                var path = RouteValue().Replace(route.Pattern, match => _bravo.GetValueOrDefault(match.Groups["name"].Value, "x"));
                using var request = new HttpRequestMessage(new HttpMethod(method), path);
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
                request.Headers.Add("Origin", Shop);
                if (method is "POST" or "PUT" or "PATCH")
                {
                    request.Content = System.Net.Http.Json.JsonContent.Create(new { question = "Tell me what you know.", query = "content" });
                }

                using var client = _host.App.GetTestClient();
                client.BaseAddress = new Uri("https://localhost");
                using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, Cancellation);
                var body = response.Content.Headers.ContentType?.MediaType == "text/event-stream" ? string.Empty : await response.Content.ReadAsStringAsync(Cancellation);
                if (response.IsSuccessStatusCode)
                {
                    failures.Add($"{method} {route.Pattern}: answered {(int)response.StatusCode} for another workspace's resource");
                }

                failures.AddRange(_secrets.Where(secret => body.Contains(secret, StringComparison.OrdinalIgnoreCase)).Select(secret => $"{method} {route.Pattern}: the answer holds '{secret}'"));
            }
        }

        failures.Should().BeEmpty();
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
                "question" or "query" or "name" or "text" => "content",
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
        _secrets.Where(secret => body.Contains(secret, StringComparison.OrdinalIgnoreCase)).Should().BeEmpty($"{response.RequestMessage!.RequestUri} must say nothing of another workspace");
    }

    private async Task<string> EmbedTokenAsync(string kind, string resource)
    {
        await using var scope = _host.App.Services.CreateAsyncScope();
        using var acting = WorkspaceScope.Begin(_alpha, _alice.User, WorkspaceRole.Owner);
        var issued = await scope.ServiceProvider.GetRequiredService<IEmbedTokens>().IssueAsync(_alice.User, _alpha, new IssueEmbedTokenRequest(kind, resource, [Shop], TimeProvider.System.GetUtcNow().AddHours(1)), Cancellation);
        issued.IsSuccess.Should().BeTrue(issued.IsFailure ? issued.Error.Message : string.Empty);
        return issued.Value.Token;
    }

    [GeneratedRegex(@"\{\*{0,2}(?<name>\w+)(:[^}]*)?\}")]
    private static partial Regex RouteValue();
}
