using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PrismRag.Client;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using Generated = PrismRag.Client.Generated.Models;

namespace PrismRag.Plugins.Nodes.Tests;

[CollectionDefinition(Name)]
public sealed class NodesDatabaseCollection : ICollectionFixture<PostgresFixture>
{
    public const string Name = "Nodes database";
}

/// <summary>The API host with the flow and data nodes enabled, and a team workspace with its owner signed in.</summary>
public sealed class NodesHost(PostgresFixture server) : IAsyncLifetime
{
    private const string Email = "nodes-owner@example.com";

    private ApiTestHost? _host;

    public PrismRagClient Owner { get; private set; } = null!;

    public async ValueTask InitializeAsync()
    {
        _host = await ApiTestHost.StartAsync(
            server,
            new ApiTestHostOptions
            {
                Plugins = [typeof(NodesPlugin).Assembly],
                Settings = new Dictionary<string, string?> { ["PrismRag:Plugins:Load:Enabled:1"] = NodesPlugin.PluginId },
            },
            TestContext.Current.CancellationToken);
        using (var anonymous = Connect())
        {
            await anonymous.V1.Auth.Bootstrap.PostAsync(new Generated.BootstrapRequest { Code = ApiTestHost.BootstrapCode, Email = Email, Password = ApiTestHost.Password, DisplayName = "Owner" }, cancellationToken: TestContext.Current.CancellationToken);
        }

        Owner = Connect();
        await Owner.V1.Auth.SignIn.PostAsync(new Generated.SignInRequest { Email = Email, Password = ApiTestHost.Password }, cancellationToken: TestContext.Current.CancellationToken);
        Owner.Workspace = (await Owner.V1.Workspaces.PostAsync(new Generated.CreateWorkspaceRequest { Name = "Nodes team" }, cancellationToken: TestContext.Current.CancellationToken))!.Id;
    }

    public async ValueTask DisposeAsync()
    {
        Owner?.Dispose();
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }
    }

    private PrismRagClient Connect() => PrismRagClient.Create(new PrismRagClientOptions { BaseAddress = _host!.Address, Transport = _host.CreateHandler(), MaxRetries = 0 });

    public async Task<(HttpStatusCode Status, JsonElement Body, string Text)> SendAsync(HttpMethod method, string path, object? body = null, string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative))
        {
            Content = body switch
            {
                null => null,
                string raw => new StringContent(raw, System.Text.Encoding.UTF8, "application/json"),
                _ => JsonContent.Create(body),
            },
        };
        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        using var response = await Owner.Http.SendAsync(request, TestContext.Current.CancellationToken);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        var json = response.Content.Headers.ContentType?.MediaType == "application/json" || response.Content.Headers.ContentType?.MediaType == "application/problem+json"
            ? JsonDocument.Parse(text).RootElement.Clone()
            : default;
        if (response.Headers.ETag?.Tag is { } tag && json.ValueKind == JsonValueKind.Object)
        {
            json = JsonSerializer.SerializeToElement(new { body = json, etag = tag });
        }

        return (response.StatusCode, json, text);
    }

    /// <summary>A published agent of the canvas given; the checklist of its draft must be clean.</summary>
    public async Task<string> PublishedAgentAsync(string canvas)
    {
        var (_, created, _) = await SendAsync(HttpMethod.Post, "api/v1/agents", new { name = $"Flow {Guid.CreateVersion7():N}" });
        var agent = created.GetProperty("body").GetProperty("id").GetString()!;
        var (_, draft, _) = await SendAsync(HttpMethod.Get, $"api/v1/agents/{agent}/draft");
        var (saved, savedBody, savedText) = await SendAsync(HttpMethod.Put, $"api/v1/agents/{agent}/draft", $$"""{"canvas":{{canvas}}}""", draft.GetProperty("etag").GetString());
        saved.Should().Be(HttpStatusCode.OK, savedText);
        savedBody.GetProperty("body").GetProperty("checklist").GetProperty("hasErrors").GetBoolean().Should().BeFalse(savedText);
        var (published, _, publishedText) = await SendAsync(HttpMethod.Post, $"api/v1/agents/{agent}:publish", new { });
        published.Should().Be(HttpStatusCode.Created, publishedText);
        return agent;
    }

    /// <summary>The events of a run's stream: their types, and the content they carried.</summary>
    public static (IReadOnlyList<string> Types, IReadOnlyList<JsonElement> Data) Events(string text)
    {
        var types = new List<string>();
        var data = new List<JsonElement>();
        foreach (var block in text.Replace("\r\n", "\n", StringComparison.Ordinal).Split("\n\n", StringSplitOptions.RemoveEmptyEntries))
        {
            var lines = block.Split('\n');
            if (lines.FirstOrDefault(line => line.StartsWith("event: ", StringComparison.Ordinal)) is { } type)
            {
                types.Add(type[7..]);
                data.Add(JsonDocument.Parse(string.Concat(lines.Where(line => line.StartsWith("data: ", StringComparison.Ordinal)).Select(line => line[6..]))).RootElement.Clone());
            }
        }

        return (types, data);
    }
}

/// <summary>Graphs of the flow nodes run by the API host's run service (WP-6.5).</summary>
[Trait("Category", "Component")]
[Collection(NodesDatabaseCollection.Name)]
public sealed class FlowIntegrationTests(NodesHost fixture) : IClassFixture<NodesHost>
{
    private static string Canvas => NodesHarness.Canvas(
        [
            NodesHarness.Begin(new { mode = "conversational", inputs = new[] { new { name = "tone", type = "dropdown", options = new[] { "warm", "plain" } } } }),
            NodesHarness.Node("route", "switch", new { cases = new[] { new { name = "greeting", condition = new { kind = "condition", left = "{{sys.query}}", @operator = "contains", right = "hello" } } } }),
            NodesHarness.Node("greet", "message", new { text = "Hello to you, in a {{begin.tone}} tone." }),
            NodesHarness.Node("other", "message", new { text = "You said: {{sys.query}}" }),
            NodesHarness.Node("count", "variable-assigner", new { assignments = new[] { new { variable = "conv.turns", operation = "add", value = 1 } } }),
        ],
        [
            NodesHarness.Edge("begin", "route"), NodesHarness.Edge("route", "greet", "greeting"), NodesHarness.Edge("route", "other"),
            NodesHarness.Edge("greet", "count"), NodesHarness.Edge("other", "count"),
        ],
        new { conversation = new[] { new { key = "turns", type = "number", @default = 0 } } });

    [Fact]
    public async Task Begin__Switch_and_Message_run_on_the_real_run_service__with_the_expected_events__and_the_session_keeps_the_variable()
    {
        var agent = await fixture.PublishedAgentAsync(Canvas);

        var (status, _, greeting) = await fixture.SendAsync(HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "hello there", inputs = new { tone = "warm" } });
        var (types, data) = NodesHost.Events(greeting);
        var session = data[0].GetProperty("run").GetString();
        var (_, _, other) = await fixture.SendAsync(HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "something else", inputs = new { tone = "plain" } });

        status.Should().Be(HttpStatusCode.OK, greeting);
        types[0].Should().Be("run.started");
        types[^1].Should().Be("run.completed");
        data.Where((_, index) => types[index] == "node.completed").Select(item => $"{item.GetProperty("nodeId").GetString()}:{item.GetProperty("data").GetProperty("port").GetString()}")
            .Should().Equal("begin:default", "route:greeting", "greet:default", "count:default");
        string.Concat(data.Where((_, index) => types[index] == "content.delta").Select(item => item.GetProperty("data").GetProperty("text").GetString())).Should().Be("Hello to you, in a warm tone.");
        var (otherTypes, otherData) = NodesHost.Events(other);
        otherData.Where((_, index) => otherTypes[index] == "node.completed").Select(item => item.GetProperty("nodeId").GetString()).Should().Contain("other").And.NotContain("greet");
        session.Should().NotBeNull();
    }

    [Fact]
    public async Task A_run_with_a_value_outside_Begins_form_is_refused_before_it_starts()
    {
        var agent = await fixture.PublishedAgentAsync(Canvas);

        var (status, body, text) = await fixture.SendAsync(HttpMethod.Post, $"api/v1/agents/{agent}/runs", new { query = "hello", inputs = new { tone = "loud" } });

        status.Should().Be(HttpStatusCode.BadRequest, text);
        body.GetProperty("errors").TryGetProperty("inputs.tone", out _).Should().BeTrue(text);
    }
}
