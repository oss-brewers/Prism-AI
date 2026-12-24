using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Audit;
using Prism.Agents.Diagnostics;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing;
using static Prism.Agents.PrismRag.Tests.PrismRagRig;

namespace Prism.Agents.PrismRag.Tests;

/// <summary>WP-5.8: telemetry and audit of retrieval (design 07, section 6.9; CTX-11, OBS-4, SEC-13). Each retrieval has its span, its counters and
/// its duration, and its <c>knowledge.retrieve</c> record; the tenant is on each; no query text or passage appears unless content capture is on.</summary>
[Trait("Category", "Component")]
public sealed class PrismRagTelemetryTests
{
    [Fact]
    public async Task Each_retrieval_has_its_span_counters_and_audit_record_with_the_tenant_and_no_content()
    {
        var fake = FakePrismRag.Standard();
        using var spans = new SpanRecorder();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(Policies).WithRetrievalTools()), Connected(),
            new RigOptions(Services: s => s.AddSingleton<IMeterFactory, TestMeterFactory>()),
            ScriptedSteps.ToolCall(PrismRagToolProvider.Retrieve, new { question = "gift refunds" }, "c1"), ScriptedSteps.Answer("Credit [2]."));
        using var metrics = new MetricRecorder(host.Services.GetRequiredService<IMeterFactory>());

        var run = await host.RunAsync(AsAnn("How are refunds paid?"), Ct);

        var retrievals = spans.Of(run.Result.Run);
        retrievals.Select(s => s.GetTagItem(PrismRagTelemetry.Origin)).Should().Equal("provider", "retrieve");
        foreach (var span in retrievals)
        {
            span.GetTagItem(PrismAgentsTelemetryNames.Attributes.TenantId).Should().Be(Tenant);
            span.GetTagItem(PrismRagTelemetry.Identity).Should().Be("user");
            ((string[])span.GetTagItem(PrismRagTelemetry.Datasets)!).Should().Equal("policies", "contracts");
            ((int)span.GetTagItem(PrismRagTelemetry.PassageCount)!).Should().BeGreaterThan(0);
            span.Tags.Should().NotContain(t => t.Key.StartsWith("prism.content.", StringComparison.Ordinal), "content capture is off");
        }

        metrics.Sum(PrismRagTelemetry.Calls).Should().Be(2);
        metrics.Sum(PrismRagTelemetry.Passages).Should().BeGreaterThan(0);
        metrics.Count(PrismRagTelemetry.Duration).Should().Be(2);
        metrics.Tenants.Should().OnlyContain(t => t == Tenant);

        var records = (await host.Services.GetRequiredService<IAuditStore>().ReadAsync(host.Tenant, AuditRange.All, Ct).ToListAsync(Ct))
            .Where(r => r.Action == AuditActions.KnowledgeRetrieve).ToList();
        records.Should().HaveCount(2).And.OnlyContain(r => r.Run == run.Result.Run && r.TargetId == "policies,contracts" && r.Outcome == "succeeded" && r.ActorId == "ann");
        records.Select(r => r.Details["origin"]).Should().Equal("provider", "retrieve");
        records.Should().OnlyContain(r => r.Details["identity"] == "user" && r.Details.ContainsKey("query_sha256") && int.Parse(r.Details["passages"], System.Globalization.CultureInfo.InvariantCulture) > 0);
        var text = string.Join('\n', records.SelectMany(r => r.Details.Values.Append(r.TargetId)));
        text.Should().NotContain("refunds").And.NotContain("Refunds are paid", "an audit record holds no query text and no passage");
    }

    [Fact]
    public async Task With_content_capture_on_the_span_holds_the_query_and_the_passages_after_the_redactor()
    {
        var fake = FakePrismRag.Standard();
        using var spans = new SpanRecorder();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(Policies)), Connected(),
            new RigOptions(Options: o => o.Telemetry.CaptureContent = true, Services: s => s.AddSingleton<Security.IRedactor>(new MaskingRedactor())), ScriptedSteps.Answer("30 days."));
        var store = host.Services.GetRequiredService<ITenantStore>();
        var current = await store.ReadSettingsAsync(host.Tenant, null, Ct);
        await store.WriteSettingsAsync(host.Tenant, current!.Settings with { CaptureContent = true }, current.Version, "test", Ct);

        var run = await host.RunAsync(AsAnn("How long do refunds take for ann@example.com?"), Ct);

        var span = spans.Of(run.Result.Run).Single();
        ((string)span.GetTagItem(PrismRagTelemetry.QueryContent)!).Should().Contain("How long do refunds take").And.Contain("[email]").And.NotContain("ann@example.com");
        ((string)span.GetTagItem(PrismRagTelemetry.PassageContent)!).Should().Contain("Refunds are paid within 30 days.");
    }

    [Fact]
    public async Task A_failed_retrieval_is_on_its_span_and_audited_as_failed_with_its_cause()
    {
        var fake = FakePrismRag.Standard();
        fake.FailWith = System.Net.HttpStatusCode.Forbidden;
        using var spans = new SpanRecorder();
        await using var host = await HostAsync(fake, a => a.UsePrismRag(r => r.Retrieve(Policies)), Connected(), ScriptedSteps.Answer("never"));

        var run = await host.RunAsync(AsAnn("refunds"), Ct);

        var span = spans.Of(run.Result.Run).Single();
        (span.Status, span.GetTagItem(PrismRagTelemetry.Outcome), span.GetTagItem(PrismAgentsTelemetryNames.Attributes.ErrorCode)).Should().Be((ActivityStatusCode.Error, "refused", AgentErrorCodes.KnowledgeUnavailable));
        var record = (await host.Services.GetRequiredService<IAuditStore>().ReadAsync(host.Tenant, AuditRange.All, Ct).ToListAsync(Ct)).Single(r => r.Action == AuditActions.KnowledgeRetrieve);
        (record.Outcome, record.Details["cause"], record.Details["passages"]).Should().Be(("failed", "refused", "0"));
    }

    private sealed class TestMeterFactory : IMeterFactory
    {
        private readonly ConcurrentBag<Meter> _meters = [];

        public Meter Create(MeterOptions options)
        {
            var meter = new Meter(options.Name, options.Version, options.Tags, scope: this);
            _meters.Add(meter);
            return meter;
        }

        public void Dispose()
        {
            foreach (var meter in _meters)
            {
                meter.Dispose();
            }
        }
    }

    private sealed class MaskingRedactor : Security.IRedactor
    {
        public string Redact(string text, Security.RedactionContext context) =>
            System.Text.RegularExpressions.Regex.Replace(text, @"\S+@\S+\.\w+", "[email]");
    }

    /// <summary>The retrieval spans of Prism-Agents' source, kept by run so that tests running at once do not see each other's.</summary>
    private sealed class SpanRecorder : IDisposable
    {
        private readonly ActivityListener _listener;
        private readonly ConcurrentQueue<Activity> _spans = new();

        public SpanRecorder()
        {
            _listener = new ActivityListener
            {
                ShouldListenTo = s => s.Name == PrismAgentsTelemetry.Name,
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = a =>
                {
                    if (a.OperationName == PrismAgentsTelemetryNames.Spans.Retrieval)
                    {
                        _spans.Enqueue(a);
                    }
                },
            };
            ActivitySource.AddActivityListener(_listener);
        }

        public IReadOnlyList<Activity> Of(RunId run) => [.. _spans.Where(s => Equals(s.GetTagItem(PrismAgentsTelemetryNames.Attributes.RunId), run.Value)).OrderBy(s => s.StartTimeUtc)];

        public void Dispose() => _listener.Dispose();
    }

    /// <summary>The measurements of the meters one host's factory made: no other test's.</summary>
    private sealed class MetricRecorder : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly ConcurrentQueue<(string Instrument, double Value, string? Tenant)> _values = new();

        public MetricRecorder(IMeterFactory factory)
        {
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, factory) && instrument.Name.StartsWith("prism.agents.retrieval", StringComparison.Ordinal))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((i, v, tags, _) => Record(i, v, tags));
            _listener.SetMeasurementEventCallback<double>((i, v, tags, _) => Record(i, v, tags));
            _listener.Start();
        }

        public IEnumerable<string?> Tenants => _values.Select(v => v.Tenant);

        public double Sum(string instrument) => _values.Where(v => v.Instrument == instrument).Sum(v => v.Value);

        public int Count(string instrument) => _values.Count(v => v.Instrument == instrument);

        public void Dispose() => _listener.Dispose();

        private void Record(Instrument instrument, double value, ReadOnlySpan<KeyValuePair<string, object?>> tags)
        {
            string? tenant = null;
            foreach (var tag in tags)
            {
                if (tag.Key == PrismAgentsTelemetryNames.Attributes.TenantId)
                {
                    tenant = tag.Value as string;
                }
            }

            _values.Enqueue((instrument.Name, value, tenant));
        }
    }
}
