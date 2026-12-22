using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.AI.Runs;
using PrismRag.Client;
using PrismRag.Plugins.Nodes;
using PrismRag.Plugins.Tools.Http;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;

namespace PrismRag.E2E.Tests.PrismWorkflow;

/// <summary>
/// Journey J3 through the API with the Prism Workflow host selected (WP-6.17, WP-6.18), as the browser journey
/// <c>JourneyJ3Tests</c> walks it on the built-in host: an agent made from the Knowledge Q&amp;A template, its greeting
/// edited and an HTTP request node to a fake order API added; a test run whose order branch fails, the trace that shows
/// it, the node debugged alone and fixed, and a run that succeeds; version 1 published and embedded; and a later edit of
/// the draft that leaves version 1 in production. Every run is a Prism Workflow instance.
/// </summary>
[Trait("Category", "E2E")]
public sealed class JourneyJ3OnPrismWorkflowTests : IAsyncLifetime
{
    private readonly PostgresFixture _server = new();
    private readonly ScriptedCompletions _script = new() { ScriptRetrieval = false };
    private OrderService? _orders;
    private ApiTestHost? _host;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _script.Features.Add("agent");
        _orders = await OrderService.StartAsync(Cancellation);
        await _server.InitializeAsync();
        _host = await PrismWorkflowApiHost.StartAsync(
            _server,
            _script,
            new Dictionary<string, string?>
            {
                ["PrismRag:Plugins:Load:Enabled:6"] = NodesPlugin.PluginId,
                ["PrismRag:Plugins:Load:Enabled:7"] = HttpToolsPlugin.PluginId,
                ["PrismRag:Http:Outbound:AllowedHosts:0"] = "127.0.0.1",
            },
            [typeof(NodesPlugin).Assembly, typeof(HttpToolsPlugin).Assembly]);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _server.DisposeAsync();
        if (_orders is not null)
        {
            await _orders.DisposeAsync();
        }
    }

    [Fact]
    public async Task Journey_J3__a_support_agent_is_built__tested__debugged__published__embedded__and_edited_while_version_1_runs__on_the_Prism_Workflow_host()
    {
        using var owner = await PrismWorkflowApiHost.SignInAsync(_host!);
        var runs = new List<string>();

        // 1. The template.
        var agent = (await OkAsync(owner, HttpMethod.Post, "api/v1/agents", new { name = "Support agent", template = "knowledge-qa" })).GetProperty("id").GetString()!;

        // 2 and 3. The greeting, and the order API after the Agent node, before the reply.
        await EditDraftAsync(owner, agent, canvas =>
        {
            Node(canvas, "begin")["config"]!["greeting"] = "Hi! How can I help?";
            ((JsonArray)canvas["nodes"]!).Add(new JsonObject
            {
                ["id"] = "http_request",
                ["type"] = "http-request",
                ["name"] = "Order",
                ["config"] = new JsonObject { ["method"] = "GET", ["url"] = new Uri(_orders!.Address, "/orders/unknown").ToString() },
            });
            var edges = (JsonArray)canvas["edges"]!;
            edges.Remove(edges.Single(edge => (string?)edge!["from"] == "agent" && (string?)edge["to"] == "message"));
            edges.Add(new JsonObject { ["from"] = "agent", ["to"] = "http_request" });
            edges.Add(new JsonObject { ["from"] = "http_request", ["to"] = "message" });
        });
        var checklist = await OkAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}:validate");
        checklist.GetProperty("items").EnumerateArray().Where(issue => issue.GetProperty("severity").GetString() == "error").Select(issue => issue.ToString()).Should().BeEmpty();

        // 4. A test run: the order branch fails, and the trace says so.
        _script.AnswerStreaming("Your order ", "is on its way.");
        var (failing, failingEvents) = await PrismWorkflowApiHost.StreamRunAsync(owner, agent, new { query = "Where is my order A-17?", mode = "test" });
        runs.Add(failing);
        failingEvents.Select(found => found.Type).Should().Contain("content.delta", "the Agent node's answer streams before the order node fails");
        (await PrismWorkflowApiHost.EndedAsync(owner, agent, failing)).GetProperty("status").GetString().Should().Be("failed");
        var trace = await OkAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs/{failing}/trace");
        var statuses = trace.GetProperty("nodes").EnumerateArray().ToDictionary(entry => entry.GetProperty("nodeId").GetString()!, entry => entry.GetProperty("status").GetString());
        statuses.Should().Contain("agent", "completed").And.Contain("http_request", "failed");

        // The failing node alone, with sample input.
        var debugged = await OkAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/nodes/http_request:debug", new { nodes = new { begin = new { query = "A-17" } } });
        debugged.GetProperty("status").GetString().Should().Be("failed", debugged.ToString());

        // Fixed, and run again.
        await EditDraftAsync(owner, agent, canvas => Node(canvas, "http_request")["config"]!["url"] = new Uri(_orders!.Address, "/orders/A-17").ToString());
        _script.AnswerStreaming("Your order ", "has shipped.");
        var (fixedRun, fixedEvents) = await PrismWorkflowApiHost.StreamRunAsync(owner, agent, new { query = "And now?", mode = "test" });
        runs.Add(fixedRun);
        fixedEvents.Select(found => found.Type).Should().Contain("content.delta").And.Contain(RunEventTypes.RunCompleted);
        var succeeded = await PrismWorkflowApiHost.EndedAsync(owner, agent, fixedRun);
        succeeded.GetProperty("status").GetString().Should().Be("succeeded", succeeded.ToString());
        succeeded.GetProperty("content").GetString().Should().EndWith("Your order has shipped.");

        // 5. Version 1, published and embedded.
        (await SendAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}:publish", new { })).Status.Should().Be(HttpStatusCode.Created);
        await OkAsync(owner, HttpMethod.Put, $"api/v1/agents/{agent}/publishing", new { @public = true, exposeInputs = false });
        var token = await OkAsync(owner, HttpMethod.Post, $"api/v1/agents/{agent}/embed-tokens", new { allowedOrigins = new[] { "https://help.example.com" }, expiresAt = _host!.App.Services.GetRequiredService<TimeProvider>().GetUtcNow().AddDays(1) });
        token.ToString().Should().NotBeNullOrEmpty();

        // 6. The draft edited later: production keeps version 1.
        await EditDraftAsync(owner, agent, canvas => Node(canvas, "begin")["config"]!["greeting"] = "Hello again!");
        var described = await OkAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}");
        described.GetProperty("publishedVersion").GetInt32().Should().Be(1);
        var first = (await OkAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/versions")).EnumerateArray().Single();
        first.GetProperty("definitionHash").GetString().Should().NotBe(described.GetProperty("draftHash").GetString(), "the draft changed after version 1 was published");

        // Every run of the journey was a Prism Workflow instance.
        (await PrismWorkflowApiHost.InstancesAsync(_host!, runs)).Should().BeEquivalentTo(runs);
    }

    private static JsonObject Node(JsonObject canvas, string id) =>
        (JsonObject)((JsonArray)canvas["nodes"]!).Single(node => (string?)node!["id"] == id)!;

    // Reads the draft, changes its canvas and saves it, as the canvas does, with the draft's entity tag.
    private static async Task EditDraftAsync(PrismRagClient owner, string agent, Action<JsonObject> change)
    {
        using var draft = await owner.Http.GetAsync(new Uri($"api/v1/agents/{agent}/draft", UriKind.Relative), Cancellation);
        draft.StatusCode.Should().Be(HttpStatusCode.OK);
        var canvas = (JsonObject)JsonNode.Parse(await draft.Content.ReadAsStringAsync(Cancellation))!["canvas"]!;
        change(canvas);
        using var save = new HttpRequestMessage(HttpMethod.Put, new Uri($"api/v1/agents/{agent}/draft", UriKind.Relative))
        {
            Content = new StringContent(new JsonObject { ["canvas"] = canvas.DeepClone() }.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        save.Headers.TryAddWithoutValidation("If-Match", draft.Headers.ETag?.ToString());
        using var saved = await owner.Http.SendAsync(save, Cancellation);
        saved.StatusCode.Should().Be(HttpStatusCode.OK, await saved.Content.ReadAsStringAsync(Cancellation));
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> SendAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        using var request = new HttpRequestMessage(method, new Uri(path, UriKind.Relative)) { Content = body is null ? null : JsonContent.Create(body) };
        using var response = await client.Http.SendAsync(request, Cancellation);
        var text = await response.Content.ReadAsStringAsync(Cancellation);
        return (response.StatusCode, text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone());
    }

    private static async Task<JsonElement> OkAsync(PrismRagClient client, HttpMethod method, string path, object? body = null)
    {
        var (status, answer) = await SendAsync(client, method, path, body);
        ((int)status).Should().BeInRange(200, 299, $"{method} {path} succeeds: {answer}");
        return answer;
    }
}
