using System.Net;
using System.Text;
using PrismRag.LoadTests.Harness;

namespace PrismRag.LoadTests.HarnessTests;

[Trait("Category", "Unit")]
public sealed class LoadDriverTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_closed_loop__runs_each_user_its_iterations__and_records_every_operation()
    {
        var recorder = new LoadRecorder(TimeProvider.System);
        var seen = new System.Collections.Concurrent.ConcurrentBag<(int User, long Iteration)>();

        await LoadDriver.RunClosedLoopAsync(
            users: 4,
            LoadPhase.ForIterations(5),
            async (user, iteration, cancellationToken) =>
            {
                seen.Add((user, iteration));
                await recorder.MeasureAsync("step", _ => Task.FromResult(Outcome.Ok), cancellationToken);
            },
            TimeProvider.System,
            Cancellation);

        seen.Should().HaveCount(20);
        seen.Select(item => item.User).Distinct().Should().BeEquivalentTo([0, 1, 2, 3]);
        recorder.Stats("step").Succeeded.Should().Be(20);
        recorder.Stats("step").Latency.Count.Should().Be(20);
    }

    [Fact]
    public async Task Outcomes__are_counted_by_kind()
    {
        var recorder = new LoadRecorder(TimeProvider.System);

        await recorder.MeasureAsync("op", _ => Task.FromResult(Outcome.Ok), Cancellation);
        await recorder.MeasureAsync("op", _ => Task.FromResult(Outcome.FromStatus(HttpStatusCode.TooManyRequests, retryAfter: true)), Cancellation);
        await recorder.MeasureAsync("op", _ => Task.FromResult(Outcome.FromStatus(HttpStatusCode.TooManyRequests, retryAfter: false)), Cancellation);
        await recorder.MeasureAsync("op", _ => Task.FromResult(Outcome.FromStatus(HttpStatusCode.ServiceUnavailable)), Cancellation);
        await recorder.MeasureAsync("op", _ => Task.FromResult(Outcome.FromStatus(HttpStatusCode.NotFound)), Cancellation);
        await recorder.MeasureAsync<Outcome>("op", _ => throw new HttpRequestException("refused"), Cancellation);

        var stats = recorder.Stats("op");
        stats.Attempts.Should().Be(6);
        stats.Succeeded.Should().Be(1);
        stats.Throttled.Should().Be(2);
        stats.ThrottledWithRetryAfter.Should().Be(1);
        stats.ServerErrors.Should().Be(1);
        stats.ClientErrors.Should().Be(1);
        stats.Exceptions.Should().Be(1);
        stats.ErrorRate.Should().BeApproximately(3.0 / 6, 1e-9, "throttling is backpressure, not an error");
        stats.Latency.Count.Should().Be(1, "only successes are timed");
    }

    [Fact]
    public async Task An_open_loop__offers_work_at_its_rate__and_counts_what_it_could_not_start()
    {
        var recorder = new LoadRecorder(TimeProvider.System);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var result = await LoadDriver.RunOpenLoopAsync(
            perSecond: 200,
            duration: TimeSpan.FromMilliseconds(300),
            maxInFlight: 2,
            async (_, cancellationToken) => await gate.Task.WaitAsync(cancellationToken),
            TimeProvider.System,
            Cancellation,
            whenOffered: () => gate.TrySetResult());

        result.Offered.Should().BeGreaterThan(20);
        (result.Started + result.Shed).Should().Be(result.Offered);
        result.Shed.Should().BeGreaterThan(0, "two slots cannot keep up with 200 a second when the work waits");
    }

    [Fact]
    public async Task Server_sent_events__are_read_with_their_ids_types_and_data()
    {
        const string Stream = "id: 1\nevent: message.started\ndata: {\"a\":1}\n\n: heartbeat\n\nid: 2\nevent: content.delta\ndata: {\"text\":\"Hel\"}\n\nid: 3\nevent: content.delta\ndata: {\"text\":\"lo\"}\n\n";
        using var content = new MemoryStream(Encoding.UTF8.GetBytes(Stream));

        var events = new List<ServerSentEvent>();
        await foreach (var item in SseReader.ReadAsync(content, Cancellation))
        {
            events.Add(item);
        }

        events.Select(item => item.Type).Should().Equal("message.started", "content.delta", "content.delta");
        events.Select(item => item.Id).Should().Equal(1, 2, 3);
        events[2].Data.Should().Be("{\"text\":\"lo\"}");
    }
}
