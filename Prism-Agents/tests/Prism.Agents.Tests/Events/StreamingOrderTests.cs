using Prism.Agents.Events;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Hosting;
using Prism.Gateway.Testing;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Events;

/// <summary>WP-1.9: the streaming path (design 04, section 7.2; AGT-5, NFR-PERF-2). Deltas arrive in order and before their step's completion;
/// a slow reader is not dropped and slows only its own run, within its bounded buffer; a reader that leaves does not end the run.</summary>
[Trait("Category", "Component")]
public sealed class StreamingOrderTests
{
    [Fact]
    public async Task Deltas_arrive_in_order_and_before_the_steps_completion()
    {
        await using var rig = await RigAsync([new ScriptedResponse { Text = "Order 42 left the warehouse on Monday morning.", ChunkSize = 5 }], runHost: true);

        var events = await rig.Host.Runner.RunStreamingAsync(Request(), Ct).CollectAsync();

        var deltas = events.OfType<ContentDeltaEvent>().ToList();
        deltas.Should().HaveCountGreaterThan(5, "the answer is streamed in chunks of five characters");
        string.Concat(deltas.Select(d => d.Text)).Should().Be("Order 42 left the warehouse on Monday morning.");
        deltas.Should().OnlyContain(d => d.Sequence == 0 && d.IsTransient && d.Step == 0);
        var completed = events.FindIndex(e => e is StepCompletedEvent);
        events.FindLastIndex(e => e is ContentDeltaEvent).Should().BeLessThan(completed, "every delta comes before its step's completion");
        events.FindIndex(e => e is ContentDeltaEvent).Should().BeGreaterThan(events.FindIndex(e => e is StepStartedEvent));
        events[^1].Should().BeOfType<RunEndedEvent>();
    }

    [Fact]
    public async Task Reasoning_is_streamed_as_reasoning_deltas()
    {
        await using var rig = await RigAsync([new ScriptedResponse { Text = "42.", Reasoning = "The order number is in the question.", ChunkSize = 8 }], runHost: true);

        var events = await rig.Host.Runner.RunStreamingAsync(Request(), Ct).CollectAsync();

        string.Concat(events.OfType<ReasoningDeltaEvent>().Select(d => d.Text)).Should().Be("The order number is in the question.");
        string.Concat(events.OfType<ContentDeltaEvent>().Select(d => d.Text)).Should().Be("42.");
    }

    [Fact]
    public async Task A_slow_reader_gets_every_event_in_order_and_its_run_completes()
    {
        await using var rig = await RigAsync([Runtime.RunEndReasonTests.Find("1"), Runtime.RunEndReasonTests.Find("2"), new ScriptedResponse { Text = "Both found, in the end.", ChunkSize = 2 }],
            host: h => h.WithOptions(o => o.RunHost.InProcess.ReaderBufferCapacity = 2), runHost: true);
        var received = new List<RunEvent>();

        await foreach (var e in rig.Host.Runner.RunStreamingAsync(Request(), Ct))
        {
            await Task.Delay(2, Ct);
            received.Add(e);
        }

        received[^1].Should().BeOfType<RunEndedEvent>().Which.Status.Should().Be(Runs.RunStatus.Completed);
        received.Where(e => e.Sequence > 0).Select(e => e.Sequence).Should().Equal(Enumerable.Range(1, received.Count(e => e.Sequence > 0)).Select(i => (long)i),
            "a reader that falls behind its buffer slows the run instead of losing events");
        string.Concat(received.OfType<ContentDeltaEvent>().Select(d => d.Text)).Should().Be("Both found, in the end.");
    }

    [Fact]
    public async Task A_reader_that_leaves_does_not_end_the_run()
    {
        await using var rig = await RigAsync([Runtime.RunEndReasonTests.Find("1"), new ScriptedResponse { Text = "Found it.", ChunkSize = 2 }],
            host: h => h.WithOptions(o => o.RunHost.InProcess.ReaderBufferCapacity = 1), runHost: true);
        var handle = await rig.Host.Runner.StartAsync(Request(), Ct);

        await foreach (var e in handle.Events)
        {
            break;
        }

        var result = await handle.WaitAsync(Ct);
        (result.Status, result.Output).Should().Be((Runs.RunStatus.Completed, "Found it."));
    }
}
