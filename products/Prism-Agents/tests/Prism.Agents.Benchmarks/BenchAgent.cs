using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Prism.Agents.Definition;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway;

namespace Prism.Agents.Benchmarks;

/// <summary>An agent in process with the in-memory stores, a model that answers at once and a tool that returns at once, so that the time of a
/// run is the runtime's own (design 13, section 9, NFR-PERF-1). The model answers from the conversation: it calls the tool <c>lookup</c> until the
/// run has <see cref="ToolSteps"/> results, then answers. Streamed, it sends <see cref="Deltas"/> updates, each carrying the time it was produced,
/// for <see cref="StreamingLatencyBenchmark"/>.</summary>
public sealed class BenchAgent : IAsyncDisposable
{
    public const string Name = "bench";

    /// <summary>The steps of a run that call the tool; the run has one more step, which answers.</summary>
    public const int ToolSteps = 10;

    /// <summary>The text updates of a streamed answer.</summary>
    public const int Deltas = 50;

    private readonly AgentTestHost _host;

    private BenchAgent(AgentTestHost host) => _host = host;

    public IAgentRunner Runner => _host.Runner;

    public static async Task<BenchAgent> StartAsync()
    {
        var model = new InstantModel();
        var host = await AgentTestHost.Create().StartingAt(DateTimeOffset.UtcNow)
            .WithModels(p =>
            {
                p.AddChatModel("instant");
                p.SetChatClient("instant", model, ModelCapabilities.Tools | ModelCapabilities.Streaming);
            })
            .WithAgent(Name, a => a.WithInstructions("You look things up.").UseModel("scripted/instant")
                .AddTool(ToolFunctions.Create((string key) => "found " + key, "lookup", "Looks a key up."), ToolRisk.ReadOnly))

            // The system's clock, not the test host's fake one: the runtime measures a step's overhead with its clock, and a fake clock that
            // does not move measures nothing.
            .WithComposition(agents => agents.UseTimeProvider(TimeProvider.System))
            .BuildAsync();
        return new BenchAgent(host);
    }

    /// <summary>What a user says for a run of <see cref="ToolSteps"/> tool steps and an answer.</summary>
    public const string LookUp = "Look ten things up.";

    /// <summary>What a user says for a run that answers at once, streamed.</summary>
    public const string Stream = "Stream an answer.";

    public static RunRequest Request(string input = LookUp) => new() { Agent = Name, Input = [new ChatMessage(ChatRole.User, input)] };

    public ValueTask DisposeAsync() => _host.DisposeAsync();

    /// <summary>The time a delta was produced, as the model writes it into the delta's text: <c>@&lt;timestamp&gt;;</c>.</summary>
    public static IEnumerable<long> Stamps(string text)
    {
        foreach (var part in text.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part.StartsWith('@') && long.TryParse(part.AsSpan(1), NumberStyles.None, CultureInfo.InvariantCulture, out var stamp))
            {
                yield return stamp;
            }
        }
    }

    private sealed class InstantModel : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default)
        {
            var list = messages as IReadOnlyList<ChatMessage> ?? [.. messages];
            var results = list.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Count();
            var message = results < Wanted(list)
                ? new ChatMessage(ChatRole.Assistant, [new FunctionCallContent("c" + results.ToString(CultureInfo.InvariantCulture), "lookup",
                    new Dictionary<string, object?> { ["key"] = results.ToString(CultureInfo.InvariantCulture) })])
                : new ChatMessage(ChatRole.Assistant, "Done.");
            return Task.FromResult(new ChatResponse(message)
            {
                ModelId = "instant",
                Usage = new UsageDetails { InputTokenCount = 10, OutputTokenCount = 2, TotalTokenCount = 12 },
                FinishReason = results < Wanted(list) ? ChatFinishReason.ToolCalls : ChatFinishReason.Stop,
            });
        }

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            var list = messages as IReadOnlyList<ChatMessage> ?? [.. messages];
            if (list.SelectMany(m => m.Contents).OfType<FunctionResultContent>().Count() < Wanted(list))
            {
                foreach (var update in (await GetResponseAsync(list, options, cancellationToken)).ToChatResponseUpdates())
                {
                    yield return update;
                }

                yield break;
            }

            for (var i = 0; i < Deltas; i++)
            {
                yield return new ChatResponseUpdate(ChatRole.Assistant, "@" + Stopwatch.GetTimestamp().ToString(CultureInfo.InvariantCulture) + ";")
                {
                    ModelId = "instant",
                    FinishReason = i == Deltas - 1 ? ChatFinishReason.Stop : null,
                };
            }
        }

        private static int Wanted(IReadOnlyList<ChatMessage> messages) =>
            messages.FirstOrDefault(m => m.Role == ChatRole.User)?.Text == Stream ? 0 : ToolSteps;

        public object? GetService(Type serviceType, object? serviceKey = null) => serviceType.IsInstanceOfType(this) ? this : null;

        public void Dispose()
        {
        }
    }
}
