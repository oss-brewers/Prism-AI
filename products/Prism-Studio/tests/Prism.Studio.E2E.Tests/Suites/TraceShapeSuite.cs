using Prism.Studio.TestSupport;

namespace Prism.Studio.E2E.Tests.Suites;

/// <summary>T12.5, <c>TraceShapeSuite</c> (STU-OBS-1; design 09, section 4, "One trace"): over the telemetry journey of T11.4 (an app's run whose
/// tool waits for an approval, decided through the inbox, and the run completed), the request to the app starts the trace; the run in the
/// components (Prism-Agents, Prism Gateway's model call) is in it; and the work resumed after the wait is in the same trace or links back to it.
/// Read from the spans the host writes as log lines, with their parents and links.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "E2E")]
public sealed class TraceShapeSuite(PostgreSqlFixture postgres)
{
    [Fact]
    public async Task One_trace_spans_the_apps_request_through_every_component_and_across_the_wait()
    {
        var outcome = await TelemetryJourney.RunAsync(postgres);
        var spans = StandardDeployment.ParseSpans("host", outcome.Output).ToList();
        spans.Should().NotBeEmpty(outcome.Output[^Math.Min(outcome.Output.Length, 3000)..]);

        var start = spans.Single(s => s.Name == "studio.app.run" && s.Attributes.GetValueOrDefault("prism.run.id") == outcome.Run);
        var trace = start.Trace;
        bool InTrace(StandardDeployment.Span span) => span.Trace == trace || span.Links.Contains(trace);

        // Before the wait: the components' spans of the run's first model call are in the request's trace.
        var inTrace = spans.Where(s => s.Trace == trace).ToList();
        var components = inTrace.Select(s => s.Source).Where(s => !s.StartsWith("Prism.Studio.", StringComparison.Ordinal)).Distinct().Order(StringComparer.Ordinal).ToList();

        // Every span of the run's own work is in its trace. Left out: a read of the run by another request (a client polling its status, in that
        // request's trace), and the work after the run's end (the title and follow-ups of the turn, a background job of its own).
        var ended = spans.Where(s => s.Name == "prism.agents.run" && s.Attributes.GetValueOrDefault("prism.run.id") == outcome.Run)
            .Select(s => s.Start.AddMilliseconds(s.Milliseconds)).DefaultIfEmpty(DateTimeOffset.MaxValue).Max();
        var runSpansOutside = spans.Where(s => s.Attributes.GetValueOrDefault("prism.run.id") == outcome.Run && !InTrace(s) && s.Start < ended
                && !(s.Name == "studio.plane.call" && s.Attributes.GetValueOrDefault("prism.studio.operation") is { } operation
                     && (operation.StartsWith("get_", StringComparison.Ordinal) || operation.StartsWith("list_", StringComparison.Ordinal))))
            .Select(s => $"{s.Name} of {s.Source}").Distinct().ToList();

        // After the wait: the run in Prism-Agents parks at the approval and is resumed: its second prism.agents.run, and what follows it within the run.
        var runs = spans.Where(s => s.Name == "prism.agents.run" && s.Attributes.GetValueOrDefault("prism.run.id") == outcome.Run).OrderBy(s => s.Start).ToList();
        var resumedAt = runs.Count > 1 ? runs[^1].Start : DateTimeOffset.MaxValue;
        var resumed = spans.Where(s => s.Start >= resumedAt && s.Start < ended && s.Attributes.GetValueOrDefault("prism.run.id") == outcome.Run
                && !s.Source.StartsWith("Prism.Studio.", StringComparison.Ordinal))
            .ToList();
        var resumedOutside = resumed.Where(s => !InTrace(s)).Select(s => $"{s.Name} of {s.Source} in {s.Trace}").Distinct().ToList();

        RequirementEvidence.Write("STU-OBS-1", nameof(TraceShapeSuite), new
        {
            spans = spans.Count,
            trace,
            spansInTrace = inTrace.Count,
            componentSourcesInTrace = components,
            resumedSpans = resumed.Count,
            resumedOutside,
            runSpansOutside,
            all = spans.OrderBy(s => s.Start).Select(s => $"{s.Start:HH:mm:ss.fff} {s.Name} of {s.Source} trace {(s.Trace == trace ? "T" : s.Trace[..8])} links [{string.Join(",", s.Links.Select(l => l == trace ? "T" : l[..8]))}] run {s.Attributes.GetValueOrDefault("prism.run.id")}").ToList(),
        });
        TestContext.Current.TestOutputHelper?.WriteLine(
            $"STU-OBS-1: {inTrace.Count} spans in the request's trace from {string.Join(", ", components)}; {resumed.Count} resumed, {resumedOutside.Count} outside");

        components.Should().Contain(s => s.StartsWith("Prism.Agents", StringComparison.Ordinal), "the run in Prism-Agents is in the request's trace");
        components.Should().Contain(s => s.StartsWith("Prism.Gateway", StringComparison.Ordinal), "the model call through Prism Gateway is in the request's trace");
        resumed.Should().NotBeEmpty("the run resumed after its approval and called the model again");
        resumedOutside.Should().BeEmpty("the work resumed after the wait is in the request's trace or links back to it");
        runSpansOutside.Should().BeEmpty("every span of the run is in its trace or links to it");
    }
}
