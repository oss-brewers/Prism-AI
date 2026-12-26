using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Agents.AI.Workflows;
using PrismRag.AI.Runs;

namespace PrismRag.AI.Tests.Runs;

/// <summary>
/// The instruments of meter <c>PrismRag.Runs</c> (WP-9.8): their names and units, which the dashboards and alerts name,
/// and the tags and values each record. Other tests record on the same meter at the same time, so each test looks only at
/// the measurements that carry a tag value of its own.
/// </summary>
[Trait("Category", "Unit")]
public sealed class RunMetricsTests
{
    [Fact]
    public void The_instruments__have_the_names_and_units_the_dashboards_use()
    {
        var published = new ConcurrentDictionary<string, Instrument>(StringComparer.Ordinal);
        using var listener = new MeterListener
        {
            InstrumentPublished = (instrument, _) =>
            {
                if (instrument.Meter.Name == RunMetrics.MeterName)
                {
                    published[instrument.Name] = instrument;
                }
            },
        };

        RunMetrics.NodeEnded("instruments-probe", "completed", TimeSpan.Zero);
        listener.Start();

        published.Keys.Should().BeEquivalentTo("prism.rag.runs.node.duration", "prism.rag.runs.ended", "prism.rag.runs.duration");
        published["prism.rag.runs.node.duration"].Unit.Should().Be("s");
        published["prism.rag.runs.ended"].Unit.Should().Be("{run}");
        published["prism.rag.runs.duration"].Unit.Should().Be("s");
        published.Values.Should().OnlyContain(instrument => !string.IsNullOrWhiteSpace(instrument.Description));
    }

    [Fact]
    public void A_node_that_ended__is_recorded_in_seconds__with_its_type_and_outcome()
    {
        using var recorder = new Recorder("node_type", "node-probe");

        RunMetrics.NodeEnded("node-probe", "failed", TimeSpan.FromMilliseconds(1500));

        recorder.Measurements.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new Measured("prism.rag.runs.node.duration", 1.5, new Dictionary<string, string?>(StringComparer.Ordinal) { ["node_type"] = "node-probe", ["outcome"] = "failed" }));
    }

    [Fact]
    public void A_run_that_came_to_rest__is_counted_once__and_its_duration_recorded_with_the_same_tags()
    {
        using var recorder = new Recorder("kind", "run-probe");

        RunMetrics.RunEnded("run-probe", "completed", TimeSpan.FromSeconds(42));

        var tags = new Dictionary<string, string?>(StringComparer.Ordinal) { ["kind"] = "run-probe", ["status"] = "completed" };
        recorder.Measurements.Should().BeEquivalentTo(
        [
            new Measured("prism.rag.runs.ended", 1, tags),
            new Measured("prism.rag.runs.duration", 42, tags),
        ]);
    }

    [Fact]
    public void A_run_that_took_no_time__has_its_duration_recorded()
    {
        using var recorder = new Recorder("kind", "instant-probe");

        RunMetrics.RunEnded("instant-probe", "cancelled", TimeSpan.Zero);

        recorder.Measurements.Select(measured => measured.Instrument).Should().BeEquivalentTo("prism.rag.runs.ended", "prism.rag.runs.duration");
    }

    [Theory]
    [InlineData(-1.0)]
    [InlineData(null)]
    public void A_run_whose_duration_is_unknown_or_negative__is_counted__without_a_duration(double? seconds)
    {
        var kind = seconds is null ? "unknown-probe" : "negative-probe";
        using var recorder = new Recorder("kind", kind);

        RunMetrics.RunEnded(kind, "failed", seconds is { } value ? TimeSpan.FromSeconds(value) : null);

        recorder.Measurements.Should().ContainSingle().Which.Instrument.Should().Be("prism.rag.runs.ended");
    }

    [Theory]
    [InlineData("llm:node-1", "llm")]
    [InlineData("retrieval:a:b", "retrieval")]
    [InlineData("standalone", "standalone")]
    [InlineData(":leading", ":leading")]
    public void The_type_of_a_node__is_what_comes_before_the_first_colon_of_its_executor_id(string executorId, string expected) =>
        RunMetrics.NodeTypeOf(executorId).Should().Be(expected);

    [Fact]
    public void The_type_of_a_node__needs_an_executor_id()
    {
        var act = () => RunMetrics.NodeTypeOf(null!);

        act.Should().Throw<ArgumentNullException>();
    }

    [Fact]
    public async Task An_instrumented_workflow__traces_its_nodes__but_not_its_build__its_messages_or_its_edges()
    {
        using var parentSource = new ActivitySource("Prism.Rag.AI.Tests.RunMetrics");
        var names = new ConcurrentQueue<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is RunMetrics.MeterName or "PrismRag.AI.Tests.RunMetrics",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        using var parent = parentSource.StartActivity("probe")!;
        var trace = parent.TraceId;
        listener.ActivityStarted = activity =>
        {
            if (activity.TraceId == trace && activity.Source.Name == RunMetrics.MeterName)
            {
                names.Enqueue(activity.DisplayName);
            }
        };
        Func<string, string> pass = text => text;
        var (first, second) = (pass.BindAsExecutor("metrics-first"), pass.BindAsExecutor("metrics-second"));

        var workflow = RunMetrics.Instrument(new WorkflowBuilder(first).AddEdge(first, second).WithOutputFrom(second)).Build();
        await using (var run = await InProcessExecution.Lockstep.RunStreamingAsync(workflow, "go", cancellationToken: TestContext.Current.CancellationToken))
        {
            await foreach (var _ in run.WatchStreamAsync(TestContext.Current.CancellationToken))
            {
            }
        }

        names.Should().Contain(name => name.Contains("metrics-first", StringComparison.Ordinal))
            .And.Contain(name => name.Contains("metrics-second", StringComparison.Ordinal))
            .And.NotContain(name => name.StartsWith("workflow.build", StringComparison.Ordinal) || name.StartsWith("message.send", StringComparison.Ordinal) || name.StartsWith("edge_group.process", StringComparison.Ordinal));
    }

    private sealed record Measured(string Instrument, double Value, IReadOnlyDictionary<string, string?> Tags);

    /// <summary>Listens to the meter's instruments, keeping the measurements whose tag <c>key</c> has the value given.</summary>
    private sealed class Recorder : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly ConcurrentQueue<Measured> _measurements = new();

        public Recorder(string key, string value)
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == RunMetrics.MeterName)
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<double>((instrument, measurement, tags, _) => Keep(instrument, measurement, tags));
            _listener.SetMeasurementEventCallback<long>((instrument, measurement, tags, _) => Keep(instrument, measurement, tags));
            _listener.Start();

            void Keep(Instrument instrument, double measurement, ReadOnlySpan<KeyValuePair<string, object?>> tags)
            {
                var all = new Dictionary<string, string?>(StringComparer.Ordinal);
                foreach (var tag in tags)
                {
                    all[tag.Key] = tag.Value?.ToString();
                }

                if (all.TryGetValue(key, out var given) && given == value)
                {
                    _measurements.Enqueue(new Measured(instrument.Name, measurement, all));
                }
            }
        }

        public IReadOnlyList<Measured> Measurements => [.. _measurements];

        public void Dispose() => _listener.Dispose();
    }
}
