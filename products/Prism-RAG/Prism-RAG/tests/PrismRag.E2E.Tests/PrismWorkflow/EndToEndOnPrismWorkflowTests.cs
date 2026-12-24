using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PrismRag.AI.Runs;
using PrismRag.Plugins.Chunking;
using PrismRag.Plugins.Nodes;
using PrismRag.Plugins.Parsing.Text;
using PrismRag.Testing.ApiHost;
using PrismRag.Testing.Infrastructure;
using PrismRag.Testing.Models;
using static PrismRag.E2E.Tests.Journeys.JourneySupport;

namespace PrismRag.E2E.Tests.PrismWorkflow;

/// <summary>
/// The platform end to end with <c>PrismRag:Plugins:WorkflowHost:Provider</c> set to <c>prismworkflow</c> (WP-6.18): the
/// ingestion scenario of Phase 3 completes, its pipelines run as Prism Workflow instances; and an agent run through the run API
/// of WP-6.4 streams its content, suspends for input, resumes on the reply and completes, and is then found by its run id
/// through Prism Workflow's own instance interface (FR-EXT-010).
/// </summary>
[Trait("Category", "E2E")]
public sealed class EndToEndOnPrismWorkflowTests : IAsyncLifetime
{
    private readonly PostgresFixture _server = new();
    private readonly ScriptedCompletions _script = new() { ScriptRetrieval = false };
    private ApiTestHost? _host;

    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    public async ValueTask InitializeAsync()
    {
        _script.Features.Add("agent");
        await _server.InitializeAsync();
        _host = await PrismWorkflowApiHost.StartAsync(
            _server,
            _script,
            new Dictionary<string, string?>
            {
                ["PrismRag:Plugins:Load:Enabled:1"] = "parsing.text",
                ["PrismRag:Plugins:Load:Enabled:2"] = "chunking.builtin",
                ["PrismRag:Plugins:Load:Enabled:6"] = NodesPlugin.PluginId,
                ["PrismRag:Jobs:Queues:ingestion:Concurrency"] = "2",
                ["PrismRag:Ingestion:Indexing:GuardDelay"] = "00:00:00.100",
                ["PrismRag:Knowledge:TransitionSet:CacheLifetime"] = "00:00:00.050",
                ["PrismRag:Plugins:WorkflowHost:Options:InstanceInterface"] = "true",
            },
            [typeof(ParsingTextPlugin).Assembly, typeof(ChunkingPlugin).Assembly, typeof(NodesPlugin).Assembly]);
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _server.DisposeAsync();
    }

    [Fact]
    public async Task The_ingestion_scenario_completes__its_pipelines_running_on_Prism_Workflow()
    {
        using var owner = await PrismWorkflowApiHost.SignInAsync(_host!);
        await OkAsync(owner, HttpMethod.Put, "api/v1/default-models/embedding", new { model = $"{ScriptedModelProvider.EmbeddingModel}@main@{ScriptedModelProvider.ProviderId}" });
        var dataset = (await OkAsync(owner, HttpMethod.Post, "api/v1/datasets", new { name = "Product manual" })).GetProperty("id").GetString()!;
        var before = await PrismWorkflowApiHost.InstanceCountAsync(_host!);

        await UploadAsync(
            owner,
            dataset,
            ("warranty.txt", "Warranty. Every kettle is covered by a warranty of two years from the date of purchase."),
            ("returns.txt", "Returns. An unused kettle may be returned within thirty days for a full refund."));
        await IngestedAsync(owner, dataset, 2);

        var documents = (await OkAsync(owner, HttpMethod.Get, $"api/v1/datasets/{dataset}/documents?limit=100")).GetProperty("items").EnumerateArray().ToList();
        documents.Should().AllSatisfy(document => document.GetProperty("stats").GetProperty("chunks").GetInt32().Should().BePositive(document.ToString()));
        (await PrismWorkflowApiHost.InstanceCountAsync(_host!)).Should().BeGreaterThanOrEqualTo(before + 2, "each document's pipeline ran as a Prism Workflow instance");
    }

    [Fact]
    public async Task An_agent_run_streams__suspends_for_input__resumes_on_the_reply__and_completes_on_Prism_Workflow()
    {
        const string Letter = "Dear manager, I request annual leave from 1 to 5 June.";
        using var owner = await PrismWorkflowApiHost.SignInAsync(_host!);
        var agent = (await OkAsync(owner, HttpMethod.Post, "api/v1/agents", new { name = "Leave", template = "form-filling" })).GetProperty("id").GetString()!;

        var (run, streamed) = await PrismWorkflowApiHost.StreamRunAsync(owner, agent, new { query = "I need some time off.", mode = "test" });

        streamed.Select(found => found.Type).Should().Contain(RunEventTypes.InputRequested);
        var request = streamed.Last(found => found.Type == RunEventTypes.InputRequested);
        using (var data = JsonDocument.Parse(request.Data))
        {
            var requestId = data.RootElement.GetProperty("data").GetProperty("requestId").GetString();
            var suspended = await OkAsync(owner, HttpMethod.Get, $"api/v1/agents/{agent}/runs/{run}");
            suspended.GetProperty("status").GetString().Should().Be("suspended", suspended.ToString());

            _script.AnswerStreaming("Dear manager, ", "I request annual leave from 1 to 5 June.");
            using var replied = await owner.Http.PostAsJsonAsync(new Uri($"api/v1/agents/{agent}/runs/{run}/responses", UriKind.Relative), new { requestId, payload = new { from = "1 June", to = "5 June", kind = "annual" } }, Cancellation);
            replied.StatusCode.Should().Be(HttpStatusCode.OK, await replied.Content.ReadAsStringAsync(Cancellation));
        }

        var resumed = await PrismWorkflowApiHost.EventsAsync(owner, agent, run, streamed[^1].Id);
        resumed.Select(found => found.Type).Should().Contain("content.delta").And.EndWith(RunEventTypes.RunCompleted);
        var ended = await PrismWorkflowApiHost.EndedAsync(owner, agent, run);
        ended.GetProperty("status").GetString().Should().Be("succeeded", ended.ToString());
        ended.GetProperty("content").GetString().Should().EndWith(Letter);
        (await PrismWorkflowApiHost.InstancesAsync(_host!, [run])).Should().Equal(run);
        await FoundThroughTheInstanceInterfaceAsync(owner, run);
    }

    // The run, by its run id, through Prism Workflow's instance interface: read only, for a platform administrator, and in the
    // run's workspace alone.
    private async Task FoundThroughTheInstanceInterfaceAsync(PrismRag.Client.PrismRagClient owner, string run)
    {
        var workspace = (await OkAsync(owner, HttpMethod.Get, "api/v1/workspaces"))[0].GetProperty("id").GetString()!;
        var (status, body) = await PrismWorkflowApiHost.InstanceInterfaceAsync(owner, HttpMethod.Get, $"instances?correlationId={run}", workspace);
        status.Should().Be(HttpStatusCode.OK, body);
        string instance;
        using (var found = JsonDocument.Parse(body))
        {
            var item = found.RootElement.GetProperty("items").EnumerateArray().Should().ContainSingle().Subject;
            item.GetProperty("correlationId").GetString().Should().Be(run);
            item.GetProperty("tenantId").GetString().Should().Be(workspace);
            item.GetProperty("status").GetString().Should().Be("Completed", body);
            instance = item.GetProperty("instanceId").GetString()!;
        }

        (status, body) = await PrismWorkflowApiHost.InstanceInterfaceAsync(owner, HttpMethod.Get, $"instances/{instance}", workspace);
        status.Should().Be(HttpStatusCode.OK, body);
        (status, body) = await PrismWorkflowApiHost.InstanceInterfaceAsync(owner, HttpMethod.Get, $"instances/{instance}/events/history", workspace);
        status.Should().Be(HttpStatusCode.OK, body);

        const string other = "ws_0123456789abcdef0123456789abcdef";
        (status, body) = await PrismWorkflowApiHost.InstanceInterfaceAsync(owner, HttpMethod.Get, $"instances?correlationId={run}", other);
        status.Should().Be(HttpStatusCode.OK, body);
        using (var none = JsonDocument.Parse(body))
        {
            none.RootElement.GetProperty("items").GetArrayLength().Should().Be(0, "another workspace does not see the run");
        }

        (status, body) = await PrismWorkflowApiHost.InstanceInterfaceAsync(owner, HttpMethod.Post, $"instances/{instance}/cancel", workspace);
        status.Should().Be(HttpStatusCode.MethodNotAllowed, "a run is acted on through the platform's run API: {0}", body);
        using var anonymous = PrismWorkflowApiHost.Anonymous(_host!);
        (status, _) = await PrismWorkflowApiHost.InstanceInterfaceAsync(anonymous, HttpMethod.Get, $"instances?correlationId={run}", workspace);
        status.Should().Be(HttpStatusCode.Unauthorized);
    }
}
