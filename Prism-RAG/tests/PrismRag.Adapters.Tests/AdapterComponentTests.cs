using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using A2A;
using PrismRag.Adapters.A2A;
using PrismRag.Adapters.AgUi;
using PrismRag.Adapters.Declarative;
using PrismRag.Client;
using PrismRag.SharedKernel.Ids;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Adapters.Tests;

[CollectionDefinition(Name)]
public sealed class AdaptersDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Adapters database";
}

/// <summary>
/// The adapters in the API host as a deployment runs it (PostgreSQL in a container, the built-in nodes, the host's own
/// JSON settings and security): a published agent whose canvas answers with a message is discovered and called over
/// A2A, run over AG-UI and over the Responses-style endpoint, and its canvas exported to the declarative format.
/// </summary>
[Trait("Category", "Component")]
[Collection(AdaptersDatabaseCollection.Name)]
public sealed class AdapterComponentTests(PostgresFixture server) : IAsyncLifetime
{
    private const string Answer = "Hello from the agent.";

    private const string Email = "adapters-owner@example.com";

    private ApiTestHost _host = null!;
    private PrismRagClient _owner = null!;
    private PrismRagClient _key = null!;
    private string _agent = string.Empty;
    private string _canvas = string.Empty;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(
            server,
            new ApiTestHostOptions
            {
                Plugins = [typeof(PrismRag.Plugins.Nodes.NodesPlugin).Assembly, typeof(A2AAdapterPlugin).Assembly, typeof(AgUiAdapterPlugin).Assembly, typeof(DeclarativeAdapterPlugin).Assembly],
                Settings = new Dictionary<string, string?>
                {
                    ["PrismRag:Plugins:Load:Enabled:1"] = PrismRag.Plugins.Nodes.NodesPlugin.PluginId,
                    ["PrismRag:Plugins:Load:Enabled:2"] = A2AAdapterPlugin.PluginId,
                    ["PrismRag:Plugins:Load:Enabled:3"] = AgUiAdapterPlugin.PluginId,
                    ["PrismRag:Plugins:Load:Enabled:4"] = DeclarativeAdapterPlugin.PluginId,
                    ["PrismRag:Adapters:Responses:Enabled"] = "true",
                },
            },
            Cancellation);
        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: Cancellation);
        }

        _owner = Connect();
        await _owner.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: Cancellation);
        _owner.Workspace = (await _owner.V1.Workspaces.PostAsync(new Generated.CreateWorkspaceRequest { Name = "Adapters team" }, cancellationToken: Cancellation))!.Id!;
        _canvas = JsonSerializer.Serialize(new
        {
            schemaVersion = "1.0",
            kind = "agent",
            nodes = new object[] { new { id = "begin", type = "begin", config = new { mode = "conversational" } }, new { id = "say", type = "message", config = new { text = Answer } } },
            edges = new[] { new { from = "begin", to = "say" } },
        });
        _agent = (await SendAsync(_owner.Http, HttpMethod.Post, "api/v1/agents", new { name = "Helpdesk", description = "Answers questions about the helpdesk.", sharingScope = "workspace" })).Body.GetProperty("id").GetString()!;
        var (_, _, etag) = await SendAsync(_owner.Http, HttpMethod.Get, $"api/v1/agents/{_agent}/draft");
        await SendAsync(_owner.Http, HttpMethod.Put, $"api/v1/agents/{_agent}/draft", new StringContent($$"""{"canvas":{{_canvas}}}""", Encoding.UTF8, "application/json"), etag);
        await SendAsync(_owner.Http, HttpMethod.Post, $"api/v1/agents/{_agent}:publish", new { });
        _key = await KeyAsync("agents:run", "chat:use");
    }

    public async ValueTask DisposeAsync()
    {
        _key.Dispose();
        _owner.Dispose();
        await _host.DisposeAsync();
    }

    [Fact]
    public async Task An_external_agent__discovers_the_published_agent__and_gets_its_answer_as_a_task()
    {
        var address = new Uri(_host.Address, $"api/v1/agents/{_agent}/a2a");
        var card = await new A2ACardResolver(address, _key.Http, "a2a/.well-known/agent-card.json").GetAgentCardAsync(Cancellation);
        using var client = new A2AClient(new Uri(card.SupportedInterfaces[0].Url), _key.Http);

        var task = (await client.SendMessageAsync(new SendMessageRequest { Message = new Message { MessageId = "m1", Role = Role.User, Parts = [Part.FromText("Hi")] } }, Cancellation)).Task!;

        card.Name.Should().Be("Helpdesk");
        card.Description.Should().Be("Answers questions about the helpdesk.");
        task.Status.State.Should().Be(TaskState.Completed);
        task.Artifacts![0].Parts[0].Text.Should().Be(Answer);
    }

    [Fact]
    public async Task An_ag_ui_client__reads_the_run_as_its_event_stream()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri($"api/v1/agents/{_agent}/ag-ui", UriKind.Relative))
        {
            Content = JsonContent.Create(new { threadId = "thread-1", runId = "run-1", state = new { }, messages = new[] { new { id = "m1", role = "user", content = "Hi" } }, tools = Array.Empty<object>(), context = Array.Empty<object>(), forwardedProps = new { } }),
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("text/event-stream"));

        using var response = await _key.Http.SendAsync(request, Cancellation);
        var body = await response.Content.ReadAsStringAsync(Cancellation);
        var events = body.Split('\n').Where(line => line.StartsWith("data:", StringComparison.Ordinal)).Select(line => JsonDocument.Parse(line[5..].Trim()).RootElement.Clone()).ToList();

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        events.Select(e => e.GetProperty("type").GetString()).Should().StartWith("RUN_STARTED").And.EndWith("RUN_FINISHED");
        string.Concat(events.Where(e => e.GetProperty("type").GetString() == "TEXT_MESSAGE_CONTENT").Select(e => e.GetProperty("delta").GetString())).Should().Be(Answer);
    }

    [Fact]
    public async Task The_responses_style_endpoint__answers_with_the_message_item()
    {
        using var response = await _key.Http.PostAsJsonAsync(new Uri("openai/v1/responses", UriKind.Relative), new { model = $"agent/{_agent}", input = "Hi" }, Cancellation);
        var body = await response.Content.ReadAsStringAsync(Cancellation);

        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var output = JsonDocument.Parse(body).RootElement.GetProperty("output");
        output.EnumerateArray().Single(item => item.GetProperty("type").GetString() == "message").GetProperty("content")[0].GetProperty("text").GetString().Should().Be(Answer);
    }

    [Fact]
    public async Task The_agents_canvas__exports_to_the_declarative_format__and_imports_back()
    {
        using var canvas = JsonDocument.Parse(_canvas);
        using var export = await _key.Http.PostAsJsonAsync(new Uri("api/v1/agents/declarative:export", UriKind.Relative), new { canvas = canvas.RootElement }, Cancellation);
        var exported = JsonDocument.Parse(await export.Content.ReadAsStringAsync(Cancellation)).RootElement;
        using var import = await _key.Http.PostAsJsonAsync(new Uri("api/v1/agents/declarative:import", UriKind.Relative), new { yaml = exported.GetProperty("yaml").GetString() }, Cancellation);
        var imported = JsonDocument.Parse(await import.Content.ReadAsStringAsync(Cancellation)).RootElement;

        export.StatusCode.Should().Be(HttpStatusCode.OK, exported.ToString());
        exported.GetProperty("yaml").GetString().Should().Contain("kind: SendActivity");
        import.StatusCode.Should().Be(HttpStatusCode.OK, imported.ToString());
        imported.GetProperty("canvas").GetProperty("nodes")[1].GetProperty("config").GetProperty("text").GetString().Should().Be(Answer);
    }

    [Fact]
    public async Task A_key_without_agents_run__is_refused_by_every_adapter()
    {
        using var chatOnly = await KeyAsync("chat:use");

        using var card = await chatOnly.Http.GetAsync(new Uri($"api/v1/agents/{_agent}/a2a/.well-known/agent-card.json", UriKind.Relative), Cancellation);
        using var agui = await chatOnly.Http.PostAsJsonAsync(new Uri($"api/v1/agents/{_agent}/ag-ui", UriKind.Relative), new { threadId = "t", runId = "r", messages = Array.Empty<object>() }, Cancellation);

        card.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        agui.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private PrismRagClient Connect() => PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = _host.Address, Transport = _host.CreateHandler(), MaxRetries = 0 });

    // A client with a key of the owner's in the team workspace, which carries the scopes given.
    private async Task<PrismRagClient> KeyAsync(params string[] scopes)
    {
        var (_, body, _) = await SendAsync(_owner.Http, HttpMethod.Post, "api/v1/api-keys", new { name = $"adapters-{IdFactory.System.NewGuid():N}", scopes });
        var client = Connect();
        client.Http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("secret").GetString());
        return client;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body, string? ETag)> SendAsync(HttpClient client, HttpMethod method, string path, object? body = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body switch { null => null, HttpContent content => content, _ => JsonContent.Create(body) } };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        using var response = await client.SendAsync(request, Cancellation);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        response.IsSuccessStatusCode.Should().BeTrue($"{method} {path}: {(int)response.StatusCode} {text}");
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone(), response.Headers.ETag?.Tag);
    }
}
