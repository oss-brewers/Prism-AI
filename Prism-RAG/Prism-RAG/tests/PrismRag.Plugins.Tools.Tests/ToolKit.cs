using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Abstractions.Sandbox;
using PrismRag.AI.Agents;
using PrismRag.AI.Canvas;
using PrismRag.Conformance;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Tools.Tests;

/// <summary>Clients for the tests: each request carries the kit's header, so the kit can tell the activation's client was used.</summary>
internal static class KitClients
{
    private static readonly ServiceProvider _services = Build();

    public static IHttpClientFactory Factory => _services.GetRequiredService<IHttpClientFactory>();

    public static HttpClient Kit() => Factory.CreateClient("kit");

    private static ServiceProvider Build()
    {
        var services = new ServiceCollection();
        services.AddHttpClient("kit").AddHttpMessageHandler(() => new KitHeader());
        services.AddHttpClient(PrismRag.Plugins.WebSearch.SearXng.SearXngProvider.ClientName);
        services.AddHttpClient(PrismRag.Plugins.WebSearch.Brave.BraveSearchProvider.ClientName);
        return services.BuildServiceProvider();
    }

    private sealed class KitHeader : DelegatingHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            request.Headers.TryAddWithoutValidation(AgentToolFixture.KitHeader, "1");
            return base.SendAsync(request, cancellationToken);
        }
    }
}

/// <summary>A tool source over plugin providers, as the platform's activator makes tools: the node's sources and services in the context.</summary>
internal sealed class PluginToolSource(IServiceProvider services, HttpClient client, IReadOnlyDictionary<string, string>? credentials, params IAgentToolProvider[] providers) : IAgentToolSource
{
    public List<AgentToolRequest> Requests { get; } = [];

    public Func<AIFunction, AIFunction> Wrap { get; init; } = function => function;

    public async ValueTask<IReadOnlyList<AITool>> CreateAsync(AgentToolRequest request, CancellationToken cancellationToken)
    {
        Requests.Add(request);
        var tools = new List<AITool>();
        foreach (var configured in request.Tools)
        {
            var name = configured.GetProperty("name").GetString()!;
            var settings = configured.TryGetProperty("settings", out var given) ? given : (JsonElement?)null;
            foreach (var provider in providers.Where(provider => provider.Describe().Any(descriptor => descriptor.Name == name)))
            {
                var made = await provider.CreateToolsAsync(new Context(request, settings, client, credentials ?? new Dictionary<string, string>(), services), cancellationToken);
                tools.AddRange(made.OfType<AIFunction>().Where(function => function.Name == name).Select(Wrap));
            }
        }

        return tools;
    }

    private sealed class Context(AgentToolRequest request, JsonElement? settings, HttpClient client, IReadOnlyDictionary<string, string> credentials, IServiceProvider services) : ToolActivationContext
    {
        public override WorkspaceId Workspace => request.Workspace;

        public override RunId? Run => request.Run;

        public override UserId? User => request.User;

        public override JsonElement? Settings => settings;

        public override HttpClient HttpClient => client;

        public override ICodeSandbox? Sandbox => null;

        public override ValueTask<string?> GetCredentialAsync(string kind, CancellationToken cancellationToken) => new(credentials.GetValueOrDefault(kind));

        public override object? GetService(Type serviceType) => serviceType == typeof(RunSourceCollector) ? request.Sources : services.GetService(serviceType);
    }
}

/// <summary>A retrieval service that answers every search with the chunks it is given.</summary>
public sealed class FakeRetrieval(params RankedChunk[] chunks) : IRetrievalService
{
    private static int _ids;

    private readonly List<RetrievalRequest> _requests = [];

    public IReadOnlyList<RetrievalRequest> Requests => _requests;

    public static RankedChunk Chunk(string text, string document = "Handbook", int page = 1) =>
        new($"chunk{Interlocked.Increment(ref _ids)}", "text", text, null, DocumentId.New(), document, DatasetId.New(), [page], null, null, [], null, null, 0.8, 0.5, 0.5, 0);

    public Task<Result<RetrievalResponse>> RetrieveAsync(RetrievalRequest request, CancellationToken cancellationToken)
    {
        _requests.Add(request);
        return Task.FromResult(Result.Success(new RetrievalResponse(chunks, [], chunks.Length, null)));
    }

    public Task<Result> CheckAsync(IReadOnlyList<DatasetId> datasets, RetrievalSettings settings, CancellationToken cancellationToken) => Task.FromResult(Result.Success());
}

/// <summary>A web search provider that answers with fixed results and records the requests.</summary>
public sealed class FakeSearch(bool requiresKey = false) : IWebSearchProvider
{
    private readonly List<WebSearchRequest> _requests = [];

    public IReadOnlyList<WebSearchRequest> Requests => _requests;

    public WebSearchDescriptor Descriptor { get; } = new() { Id = "fake", DisplayName = "Fake", RequiresCredential = requiresKey };

    public Task<IReadOnlyList<WebResult>> SearchAsync(WebSearchRequest request, CancellationToken cancellationToken)
    {
        _requests.Add(request);
        return Task.FromResult<IReadOnlyList<WebResult>>([new WebResult("Ferries", new Uri("https://example.org/ferries"), "Timetables of the north sea ferries.")]);
    }
}

/// <summary>Runs a canvas in lockstep, answering the requests it asks with the function given.</summary>
internal static class Lockstep
{
    public static async Task<List<WorkflowEvent>> RunAsync(NodeCatalog catalog, string canvas, AgentRunInput input, IServiceProvider services, Func<JsonElement, JsonElement?>? reply = null)
    {
        var workspace = WorkspaceId.New();
        var compiled = new CanvasCompiler(catalog).CompileForRun(CanvasSerializer.Deserialize(canvas), workspace, services, new RunActivationContext(RunId.New(), workspace, EnvironmentVariables.Empty));
        var events = new List<WorkflowEvent>();
        await using var run = await InProcessExecution.Lockstep.RunStreamingAsync(compiled.Workflow, input.ToJson(), cancellationToken: TestContext.Current.CancellationToken);
        await foreach (var workflowEvent in run.WatchStreamAsync(TestContext.Current.CancellationToken))
        {
            events.Add(workflowEvent);
            if (workflowEvent is RequestInfoEvent request)
            {
                if (reply?.Invoke(request.Request.Data.As<JsonElement>()) is not { } answer)
                {
                    break;
                }

                await run.SendResponseAsync(request.Request.CreateResponse(answer));
            }
        }

        return events;
    }

    public static string Canvas(object[] nodes, object[] edges) => JsonSerializer.Serialize(new { schemaVersion = "1.0", kind = "agent", nodes, edges });

    public static JsonElement Outputs(IEnumerable<WorkflowEvent> events, string node) =>
        JsonDocument.Parse(events.OfType<NodeCompletedEvent>().Last(completed => completed.NodeId == node).Outputs ?? "null").RootElement.Clone();

    public static IReadOnlyList<string> Failures(IEnumerable<WorkflowEvent> events) => [.. events.OfType<NodeFailedEvent>().Select(failed => $"{failed.Code}: {failed.Message}")];
}
