using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.AI.Agents;
using PrismRag.AI.Canvas;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;
using static PrismRag.Plugins.Nodes.Tests.NodesHarness;

namespace PrismRag.Plugins.Nodes.Tests;

/// <summary>
/// Agent sessions replayed (WP-6.6): for each of three canonical flows, tool use, structured output and an answer
/// grounded in retrieval, an Agent node runs against a model that answers only a request holding what the session
/// expects of it, so a change that loses a prompt, a tool result, the knowledge or the repair fails here; the node's
/// outputs must be those the session ends with.
/// </summary>
[Trait("Category", "Component")]
public sealed class AgentNodeCassetteTests
{
    public static TheoryData<string> Cassettes => [.. Directory.GetFiles(Path.Combine(AppContext.BaseDirectory, "Cassettes"), "*.json").Select(path => Path.GetFileNameWithoutExtension(path)!).Order(StringComparer.Ordinal)];

    [Theory]
    [MemberData(nameof(Cassettes))]
    public async Task The_agent_node__gives_the_recorded_outputs(string cassette)
    {
        using var recording = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Cassettes", cassette + ".json"), TestContext.Current.CancellationToken));
        var root = recording.RootElement;
        var dataset = DatasetId.New().ToString();
        var config = JsonSerializer.Deserialize<JsonElement>(root.GetProperty("config").GetRawText().Replace("{dataset}", dataset, StringComparison.Ordinal));
        using var model = new ReplayChatClient(root.GetProperty("turns"));
        var tools = root.TryGetProperty("tools", out var results)
            ? results.EnumerateObject().Select(tool => (AITool)AIFunctionFactory.Create((AIFunctionArguments _) => tool.Value.GetString(), tool.Name, $"The tool {tool.Name}.")).ToArray()
            : [];
        var chunks = root.TryGetProperty("chunks", out var passages)
            ? passages.EnumerateArray().Select(chunk => FakeRetrieval.Chunk(chunk.GetProperty("text").GetString()!, chunk.GetProperty("document").GetString()!, chunk.GetProperty("page").GetInt32())).ToArray()
            : [];
        await using var services = ModelServices.Build(new FakeModels(model), collection => collection
            .AddSingleton<IAgentToolSource>(new FakeTools(tools))
            .AddSingleton<IRetrievalService>(new FakeRetrieval(chunks))
            .AddSingleton<ICitationService>(new MarkerCitations()));

        var run = await RunAsync(
            Canvas([Begin(), new { id = "agent", type = "agent", config }], [Edge("begin", "agent")]),
            new AgentRunInput { Query = root.GetProperty("query").GetString() },
            services: services);

        run.Failures.Should().BeEmpty($"the session {cassette} replays to its end");
        model.Unused.Should().BeEmpty("every recorded answer was asked for");
        var outputs = run.Outputs("agent");
        var expected = root.GetProperty("expected");
        if (expected.TryGetProperty("content", out var content))
        {
            outputs.GetProperty("content").GetString().Should().EndWith(content.GetString());
        }

        if (expected.TryGetProperty("structured", out var structured))
        {
            JsonSerializer.Serialize(outputs.GetProperty("structured")).Should().Be(JsonSerializer.Serialize(structured));
        }

        if (expected.TryGetProperty("toolCalls", out var calls))
        {
            run.Events.OfType<AgentResponseUpdateEvent>().SelectMany(update => update.Update.Contents).OfType<FunctionCallContent>().Select(call => call.Name)
                .Should().Equal(calls.EnumerateArray().Select(call => call.GetString()));
        }

        if (expected.TryGetProperty("citedSources", out var cited))
        {
            outputs.GetProperty("references").GetProperty("citations").EnumerateArray().SelectMany(span => span.GetProperty("sources").EnumerateArray()).Select(source => source.GetInt32())
                .Should().Equal(cited.EnumerateArray().Select(source => source.GetInt32()));
        }
    }

    // A model that answers a request with the first unused recorded turn whose expectations the request meets, and fails one it does not recognise.
    private sealed class ReplayChatClient(JsonElement turns) : IChatClient
    {
        private readonly List<JsonElement> _turns = [.. turns.EnumerateArray().Select(turn => turn.Clone())];
        private int _calls;

        public IReadOnlyList<JsonElement> Unused => _turns;

        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            await GetStreamingResponseAsync(messages, options, cancellationToken).ToChatResponseAsync(cancellationToken);

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.Yield();
            var request = Text(messages, options);
            var turn = _turns.FirstOrDefault(candidate => candidate.GetProperty("match").EnumerateArray().All(expected => request.Contains(expected.GetString()!, StringComparison.Ordinal)));
            if (turn.ValueKind == JsonValueKind.Undefined)
            {
                throw new InvalidOperationException($"No recorded answer matches the request:\n{request}");
            }

            _turns.Remove(turn);
            if (turn.TryGetProperty("call", out var call))
            {
                var arguments = call.GetProperty("arguments").EnumerateObject().ToDictionary(argument => argument.Name, argument => (object?)argument.Value.Clone());
                yield return new ChatResponseUpdate(ChatRole.Assistant, [new FunctionCallContent($"call_{++_calls}", call.GetProperty("name").GetString()!, arguments)]);
            }
            else
            {
                foreach (var piece in turn.GetProperty("answer").EnumerateArray())
                {
                    yield return new ChatResponseUpdate(ChatRole.Assistant, piece.GetString());
                }
            }

            yield return new ChatResponseUpdate { Contents = [new UsageContent(new UsageDetails { InputTokenCount = request.Length / 4, OutputTokenCount = 10 })] };
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }

        // What a request says: the instructions, each message's text and each tool result.
        private static string Text(IEnumerable<ChatMessage> messages, ChatOptions? options)
        {
            var text = new StringBuilder(options?.Instructions).Append('\n');
            foreach (var message in messages)
            {
                text.Append(message.Text).Append('\n');
                foreach (var result in message.Contents.OfType<FunctionResultContent>())
                {
                    text.Append(result.Result).Append('\n');
                }
            }

            return text.ToString();
        }
    }

    // Cites the whole answer to each source whose marker [n] it holds.
    private sealed class MarkerCitations : ICitationService
    {
        public Task<CitedAnswer> AttributeAsync(string answer, IReadOnlyList<SuppliedSource> sources, CitationOptions options, CancellationToken cancellationToken)
        {
            var cited = sources.Where(source => answer.Contains($"[{source.Id}]", StringComparison.Ordinal)).ToList();
            return Task.FromResult(new CitedAnswer(answer, cited.Count == 0 ? [] : [new CitationSpan(0, answer.Length, [.. cited.Select(source => source.Id)])], []));
        }

        public string RenderInline(CitedAnswer answer) => answer.Text;
    }
}
