using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Sandbox;
using PrismRag.AI.Agents;
using PrismRag.Parity.Tests.Infrastructure;
using PrismRag.Parity.Tests.Pipelines;
using PrismRag.Plugins.Tools.Retrieval;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Parity.Tests.Tools;

/// <summary>A tool call as a model makes it: the tool's name and its arguments as JSON.</summary>
internal sealed record ToolCall(string Tool, string Arguments);

/// <summary>One investigation: the documents its tools are confined to (none: the whole dataset) and its calls, in order.</summary>
internal sealed record ToolSession(string Name, IReadOnlyList<string>? Documents, IReadOnlyList<ToolCall> Calls);

/// <summary>What a session's calls returned, and the passages registered for citation, by number.</summary>
internal sealed record ToolSessionOutcome(IReadOnlyList<string> Outputs, IReadOnlyList<SuppliedSource> Sources);

/// <summary>The path under test of <see cref="AgenticToolParityTests"/>: a session's calls to the retrieval tools of an agent.</summary>
internal interface IAgenticToolPath
{
    Task<ToolSessionOutcome> RunAsync(FixtureCorpus corpus, ToolSession session, CancellationToken cancellationToken);
}

/// <summary>
/// The platform's retrieval tools (<c>PrismRag.Plugins.Tools.Retrieval</c>): the agentic tools of <c>AgenticTools</c>
/// (<c>grep_chunks</c>, <c>search_keyword_chunks</c>, <c>search_semantic_chunks</c>, <c>search_metadata</c>,
/// <c>list_chunks</c>, <c>think</c>) invoked as the model invokes them, by name with JSON arguments, over the Retrieval
/// module's chunk reader; and <c>search_datasets</c> of <c>RetrievalToolProvider</c> over the retrieval service, top 3.
/// One citation registry and one set of document handles serve the session, as they serve a run. Not covered:
/// <c>run_script</c>, which needs a code sandbox, and the navigation tools, which need compiled knowledge.
/// </summary>
internal sealed class PlatformAgenticToolPath : IAgenticToolPath
{
    public async Task<ToolSessionOutcome> RunAsync(FixtureCorpus corpus, ToolSession session, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(corpus);
        ArgumentNullException.ThrowIfNull(session);
        await using var scope = corpus.Services.CreateAsyncScope();
        var sources = new RunSourceCollector();
        var handles = new AgenticHandles();
        IReadOnlyList<DocumentId>? documents = session.Documents is { } names ? [.. names.Select(name => corpus.Documents.Single(document => document.Name == name).Id)] : null;
        var tools = new AgenticTools(scope.ServiceProvider.GetRequiredService<IChunkReader>(), [FixtureCorpus.Dataset], documents, sources, handles).Create();
        var context = new ParityToolContext(scope.ServiceProvider, sources);
        var outputs = new List<string>();
        foreach (var call in session.Calls)
        {
            var arguments = new AIFunctionArguments(JsonSerializer.Deserialize<Dictionary<string, object?>>(call.Arguments)!);
            if (call.Tool == RetrievalToolProvider.Name)
            {
                outputs.Add(await RetrievalToolProvider.SearchAsync(context, [FixtureCorpus.Dataset], 3, ToolArguments.Text(arguments, "query") ?? string.Empty, cancellationToken));
                continue;
            }

            var tool = tools.Single(candidate => candidate.Name == call.Tool);
            outputs.Add(Convert.ToString(await tool.InvokeAsync(arguments, cancellationToken), System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty);
        }

        return new ToolSessionOutcome(outputs, sources.Sources);
    }

    // What a tool is activated with in a run: the run's services and its citation registry.
    private sealed class ParityToolContext(IServiceProvider services, RunSourceCollector sources) : ToolActivationContext
    {
        public override WorkspaceId Workspace => PipelineCase.Workspace;

        public override RunId? Run => null;

        public override UserId? User => null;

        public override JsonElement? Settings => null;

        public override HttpClient HttpClient => throw new NotSupportedException("The retrieval tools make no HTTP call.");

        public override ICodeSandbox? Sandbox => null;

        public override ValueTask<string?> GetCredentialAsync(string kind, CancellationToken cancellationToken) => ValueTask.FromResult<string?>(null);

        public override object? GetService(Type serviceType) => serviceType == typeof(RunSourceCollector) ? sources : services.GetService(serviceType);
    }
}

/// <summary>
/// (d) Each agentic retrieval tool's output for a set of scripted calls over the fixture corpus, as a model would make
/// them in two investigations, and the passages the calls registered for citation. Fixture: <c>parity/tools/agentic.json</c>.
/// </summary>
public sealed class AgenticToolParityTests
{
    private static readonly ToolSession[] _sessions =
    [
        new("whole-dataset", null,
        [
            new("think", """{"thought":"Find how long the pairing button is held, then the warranty."}"""),
            new("think", """{"thought":""}"""),
            new("grep_chunks", """{"pattern":"pairing button for \\d+ seconds"}"""),
            new("grep_chunks", """{"pattern":"warrant(y|ies)","doc_scope":["d1"]}"""),
            new("grep_chunks", """{"pattern":"("}"""),
            new("grep_chunks", """{"pattern":""}"""),
            new("grep_chunks", """{"pattern":"warranty","doc_scope":["d42"]}"""),
            new("search_keyword_chunks", """{"queries":["warranty years","pairing button seconds"]}"""),
            new("search_keyword_chunks", """{"queries":["filter cartridge"],"doc_scope":["d2"]}"""),
            new("search_keyword_chunks", """{"queries":[]}"""),
            new("search_semantic_chunks", """{"queries":["how heavy is the device","battery life"]}"""),
            new("search_metadata", """{"conditions":[{"key":"doc_kind","operator":"=","value":"warranty"},{"key":"product","operator":"contains","value":"air"}],"logic":"and"}"""),
            new("search_metadata", """{"conditions":[{"key":"product","operator":"=","value":"kelsall-water-filter"},{"key":"product","operator":"=","value":"oakham-smart-lock"}],"logic":"or"}"""),
            new("search_metadata", """{"conditions":[{"key":"doc_kind","operator":"contains"}]}"""),
            new("search_metadata", """{"conditions":[]}"""),
            new("list_chunks", """{"doc_id":"d1","chunk_ids":["1"],"neighbours":1}"""),
            new("list_chunks", """{"doc_id":"d1","chunk_ids":["[ref=2]","ref=999"],"neighbours":0}"""),
            new("list_chunks", """{"doc_id":"d99","chunk_ids":["1"]}"""),
            new("list_chunks", """{"doc_id":"d1","chunk_ids":[]}"""),
            new("search_datasets", """{"query":"How long is the warranty on the Calder Smart Thermostat?"}"""),
            new("search_datasets", """{"query":""}"""),
        ]),
        new("two-documents", ["kelsall-water-filter-user-guide.docx", "kelsall-water-filter-warranty.md"],
        [
            new("grep_chunks", """{"pattern":"(?i)filter"}"""),
            new("search_keyword_chunks", """{"queries":["warranty","reset button"]}"""),
            new("search_semantic_chunks", """{"queries":["how long is the warranty"]}"""),
            new("search_metadata", """{"conditions":[{"key":"doc_kind","operator":"≠","value":"warranty"}]}"""),
            new("list_chunks", """{"doc_id":"d1","chunk_ids":["1","2"],"neighbours":2}"""),
        ]),
    ];

    [Fact]
    public async Task The_retrieval_tools__answer_scripted_calls_as_they_did_at_the_fixed_point()
    {
        using var corpus = await FixtureCorpus.CreateAsync(TestContext.Current.CancellationToken);
        IAgenticToolPath path = new PlatformAgenticToolPath();
        var records = new JsonArray();
        foreach (var session in _sessions)
        {
            var outcome = await path.RunAsync(corpus, session, TestContext.Current.CancellationToken);
            records.Add(new JsonObject
            {
                ["session"] = session.Name,
                ["documents"] = session.Documents is { } documents ? new JsonArray([.. documents.Select(name => (JsonNode?)JsonValue.Create(name))]) : null,
                ["calls"] = new JsonArray([.. session.Calls.Select((call, index) => (JsonNode?)new JsonObject
                {
                    ["tool"] = call.Tool,
                    ["arguments"] = JsonNode.Parse(call.Arguments),
                    ["output"] = outcome.Outputs[index],
                })]),
                ["sources"] = new JsonArray([.. outcome.Sources.Select(source => (JsonNode?)new JsonObject
                {
                    ["id"] = source.Id,
                    ["chunkId"] = source.ChunkId,
                    ["document"] = source.DocumentName,
                    ["pages"] = new JsonArray([.. source.Pages.Select(page => (JsonNode?)JsonValue.Create(page))]),
                    ["textSha256"] = ParityFixture.Sha256(source.Text),
                    ["score"] = source.Score is { } score ? ParityFixture.Score(score) : null,
                })]),
            });
        }

        ParityFixture.Verify("tools/agentic.json", new JsonObject { ["sessions"] = records });
    }
}
