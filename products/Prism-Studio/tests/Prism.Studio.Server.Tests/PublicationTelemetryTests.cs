using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Net;
using Prism.Studio.TestSupport;

namespace Prism.Studio.Server.Tests;

/// <summary>The telemetry of a publication (L11, section 5; design 09, section 4): the span <c>studio.publish</c> with the design, the mode, the
/// kind, the artefacts written and the outcome; the counter <c>prism.studio.publications</c> and the histogram
/// <c>prism.studio.publication.duration</c>, by outcome, a refusal by its code.</summary>
[Collection(PostgreSqlCollection.Name)]
[Trait("Category", "Component")]
public sealed class PublicationTelemetryTests(PostgreSqlFixture postgres) : IDisposable
{
    private readonly ConcurrentQueue<Activity> _spans = new();
    private readonly ConcurrentQueue<(string Instrument, double Value, string? Outcome)> _measures = new();
    private ActivityListener? _listener;
    private MeterListener? _meter;

    public void Dispose()
    {
        _listener?.Dispose();
        _meter?.Dispose();
    }

    private void Listen()
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name is "Prism.Studio.Publishing" or "Prism.Studio.Design",
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = span => _spans.Enqueue(span),
        };
        ActivitySource.AddActivityListener(_listener);
        _meter = new MeterListener
        {
            InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Name is "prism.studio.publications" or "prism.studio.publication.duration" or "prism.studio.validation.findings")
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            },
        };
        _meter.SetMeasurementEventCallback<long>((instrument, value, tags, _) => _measures.Enqueue((instrument.Name, value, Outcome(tags) ?? Tag(tags, "prism.studio.code"))));
        _meter.SetMeasurementEventCallback<double>((instrument, value, tags, _) => _measures.Enqueue((instrument.Name, value, Outcome(tags))));
        _meter.Start();
    }

    private static string? Outcome(ReadOnlySpan<KeyValuePair<string, object?>> tags) => Tag(tags, "outcome");

    private static string? Tag(ReadOnlySpan<KeyValuePair<string, object?>> tags, string name)
    {
        foreach (var tag in tags)
        {
            if (tag.Key == name)
            {
                return tag.Value as string;
            }
        }

        return null;
    }

    [Fact]
    public async Task A_publication_and_a_refusal_each_leave_a_span_a_count_and_a_duration_with_their_outcome()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, _, design) = await PublishRoutesTests.DesignAsync(rig);
        var hash = await PublishRoutesTests.SaveAsync(ada, design, PublishRoutesTests.Agent("Help customers."));
        Listen();

        (await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = hash })).Response.StatusCode.Should().Be(HttpStatusCode.Created);
        (await ada.SendAsync(HttpMethod.Post, $"{design}:publish", new { draftHash = new string('0', 64) })).Response.StatusCode.Should().Be(HttpStatusCode.Conflict);

        var spans = _spans.Where(s => s.OperationName == "studio.publish").ToList();
        spans.Should().HaveCount(2);
        var published = spans[0];
        (published.GetTagItem("prism.studio.mode"), published.GetTagItem("prism.studio.design"), published.GetTagItem("prism.studio.kind"), published.GetTagItem("outcome"))
            .Should().Be(("publish", "helper", "agent", "ok"));
        ((int)published.GetTagItem("prism.studio.artefacts")!).Should().BeGreaterThan(0);
        published.GetTagItem("prism.tenant.id").Should().Be("acme");
        var refused = spans[1];
        (refused.GetTagItem("prism.studio.kind"), refused.GetTagItem("outcome")).Should().Be(("none", "studio.design.draft_changed"));

        _measures.Where(m => m.Instrument == "prism.studio.publications").Select(m => (m.Value, m.Outcome)).Should().Equal((1d, "ok"), (1d, "studio.design.draft_changed"));
        _measures.Where(m => m.Instrument == "prism.studio.publication.duration").Select(m => m.Outcome).Should().Equal("ok", "studio.design.draft_changed");
        _measures.Where(m => m.Instrument == "prism.studio.publication.duration").Should().OnlyContain(m => m.Value >= 0);
    }

    [Fact]
    public async Task A_validation_leaves_a_span_with_its_stage_and_findings_by_severity_and_counts_each_finding_by_its_code()
    {
        await using var rig = await ServerRig.CreateAsync(postgres);
        var (ada, _, design) = await PublishRoutesTests.DesignAsync(rig);
        var hash = await PublishRoutesTests.SaveAsync(ada, design, PublishRoutesTests.Agent(""));
        Listen();

        var (validated, checklist) = await ada.SendAsync(HttpMethod.Post, $"{design}/draft:validate", new { baseHash = hash });

        validated.StatusCode.Should().Be(HttpStatusCode.OK, checklist.ToString());
        var errors = checklist.GetProperty("counts").GetProperty("error").GetInt32();
        var span = _spans.Where(s => s.OperationName == "studio.validate").Should().ContainSingle().Subject;
        span.GetTagItem("prism.studio.stage").Should().Be("draft");
        span.GetTagItem("prism.studio.findings.error").Should().Be(errors);
        span.GetTagItem("prism.tenant.id").Should().Be("acme");
        var counted = _measures.Where(m => m.Instrument == "prism.studio.validation.findings").ToList();
        counted.Should().NotBeEmpty("an agent without instructions has findings");
        counted.Should().OnlyContain(m => m.Value == 1 && m.Outcome != null && m.Outcome.StartsWith("CNV-", StringComparison.Ordinal));
    }
}
