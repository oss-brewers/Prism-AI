using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.AI;
using Prism.Agents.Events;
using Prism.Agents.Testing;
using Prism.Gateway;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Events;

/// <summary>WP-1.9, exit criterion 5 of phase 1: the streaming path delivers each delta within the budget of NFR-PERF-2 (design 04, section 7.2:
/// 5 ms at the 95th percentile), measured in the component tier from the moment the provider's client yields an update to the moment the
/// caller's enumerator receives its delta, through Prism Gateway, the model chain, the stepper and the in-process host. Plan 02 names this a
/// perf test of <c>tests/Prism.Agents.Benchmarks</c>, which does not exist; the criterion asks for the component tier (STATUS.md, section 4).</summary>
[Trait("Category", "Component")]
[Collection(LatencyCollection.Name)]
public sealed class StreamingLatencyBenchmark
{
    private const int Updates = 400;
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(5);

    [Fact]
    public async Task A_delta_reaches_the_caller_within_the_budget_at_the_95th_percentile()
    {
        var provider = new TimedClient(Updates);
        await using var host = await AgentTestHost.Create()
            .WithModels(p =>
            {
                p.AddChatModel("timed");
                p.SetChatClient("timed", provider, ModelCapabilities.Streaming | ModelCapabilities.Tools);
            })
            .WithAgent("streamer", a => a.WithInstructions("Stream.").UseModel("scripted/timed"))
            .BuildAsync(Ct);
        var latencies = new List<TimeSpan>();

        await foreach (var e in host.Runner.RunStreamingAsync(new RunRequest { Agent = "streamer", Input = [Ask("Stream, please.")] }, Ct))
        {
            if (e is ContentDeltaEvent delta && provider.Yielded.TryGetValue(delta.Text, out var at))
            {
                latencies.Add(Stopwatch.GetElapsedTime(at));
            }
        }

        latencies.Should().HaveCount(Updates, "every update reaches the caller as a delta");
        var measured = latencies.Skip(20).Order().ToList();
        var p95 = measured[(int)Math.Ceiling(measured.Count * 0.95) - 1];
        p95.Should().BeLessThan(Budget, $"the 95th percentile of the path is {p95.TotalMilliseconds:0.000} ms, against a budget of 5 ms (NFR-PERF-2)");
    }

    // A provider's client that streams numbered updates and notes when it yields each one.
    private sealed class TimedClient(int updates) : IChatClient
    {
        public ConcurrentDictionary<string, long> Yielded { get; } = new(StringComparer.Ordinal);

        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null, CancellationToken cancellationToken = default) =>
            Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, string.Concat(Enumerable.Range(0, updates).Select(Text)))));

        public async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            for (var i = 0; i < updates; i++)
            {
                await Task.Yield();
                var text = Text(i);
                Yielded[text] = Stopwatch.GetTimestamp();
                yield return new ChatResponseUpdate(ChatRole.Assistant, text) { MessageId = "m1" };
            }

            yield return new ChatResponseUpdate { FinishReason = ChatFinishReason.Stop, MessageId = "m1" };
        }

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose()
        {
        }

        private static string Text(int i) => string.Create(CultureInfo.InvariantCulture, $"<{i}>");
    }
}

/// <summary>The latency of the streaming path is measured with no other test of the process running beside it, so that what is measured is the
/// path and not the thread pool's queue.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class LatencyCollection
{
    public const string Name = "Streaming latency";
}
