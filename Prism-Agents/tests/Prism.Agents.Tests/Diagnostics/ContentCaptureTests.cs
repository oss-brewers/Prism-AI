using System.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Contexts;
using Prism.Agents.Runs;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Agents.Tests.Contexts;
using Prism.Agents.Tests.Runtime;
using static Prism.Agents.Diagnostics.PrismAgentsTelemetryNames;
using static Prism.Agents.Tests.Hosting.Hosts;
using static Prism.Agents.Tests.Runtime.Steppers;

namespace Prism.Agents.Tests.Diagnostics;

/// <summary>WP-8.1: content in telemetry (design 11, section 5; OBS-4, SEC-8, SUITE-OBS-7): with capture off, a marker placed in the input, the
/// tool's arguments, its result, a provider's passage and the answer appears in no span, metric or log record; with capture on for the deployment
/// and the tenant, it reaches the spans only as the redactor left it, and never a log record.</summary>
[Trait("Category", "Component")]
public sealed class ContentCaptureTests
{
    private const string Marker = "ZEBRA-7F3A-MARKER";

    [Fact]
    public async Task With_capture_off_the_marker_appears_in_no_span_metric_or_log()
    {
        var telemetry = await RunAsync(capture: false, redactor: null);

        telemetry.Texts.Should().NotContain(t => t.Contains(Marker, StringComparison.Ordinal));
        telemetry.Spans.Should().Contain(s => s.OperationName.StartsWith(Spans.ExecuteTool, StringComparison.Ordinal), "the tool span exists, without its content");
        telemetry.Spans.Should().Contain(s => s.OperationName == Spans.Context);
        telemetry.Spans.Should().NotContain(s => s.GetTagItem(Attributes.ToolCallArguments) != null || s.GetTagItem(Attributes.StepOutput) != null);
    }

    [Fact]
    public async Task With_capture_on_the_marker_appears_on_spans_after_redaction_and_never_in_a_log()
    {
        var telemetry = await RunAsync(capture: true, redactor: new MarkerRedactor());

        telemetry.Texts.Should().NotContain(t => t.Contains(Marker, StringComparison.Ordinal), "content passes the redactor before it reaches a span");
        var tool = telemetry.Spans.Single(s => s.OperationName.StartsWith(Spans.ExecuteTool, StringComparison.Ordinal));
        ((string?)tool.GetTagItem(Attributes.ToolCallArguments)).Should().Contain("[redacted]");
        ((string?)tool.GetTagItem(Attributes.ToolCallResult)).Should().Contain("[redacted]");
        telemetry.Spans.Should().Contain(s => s.OperationName == Spans.Step && ((string?)s.GetTagItem(Attributes.StepOutput) ?? "").Contains("[redacted]"));
        telemetry.Spans.Should().Contain(s => s.OperationName == Spans.Context && ((string?)s.GetTagItem(Attributes.ContextContent) ?? "").Contains("[redacted]"));
        telemetry.Logs.Should().NotContain(t => t.Contains("[redacted]", StringComparison.Ordinal), "a log record never carries content");
    }

    [Fact]
    public async Task With_capture_on_and_no_redactor_the_content_reaches_the_spans_as_it_is()
    {
        var telemetry = await RunAsync(capture: true, redactor: null);

        var tool = telemetry.Spans.Single(s => s.OperationName.StartsWith(Spans.ExecuteTool, StringComparison.Ordinal));
        ((string?)tool.GetTagItem(Attributes.ToolCallArguments)).Should().Contain(Marker);
        telemetry.Logs.Should().NotContain(t => t.Contains(Marker, StringComparison.Ordinal), "a log record never carries content");
    }

    [Fact]
    public async Task The_deployment_alone_does_not_capture_a_tenants_content()
    {
        var telemetry = await RunAsync(capture: true, redactor: null, tenantAllows: false);

        telemetry.Texts.Should().NotContain(t => t.Contains(Marker, StringComparison.Ordinal), "content is captured only when the tenant allows it too");
    }

    private static async Task<Captured> RunAsync(bool capture, IRedactor? redactor, bool tenantAllows = true)
    {
        using var spans = new SpanCapture();
        var logs = new LogCapture();
        await using var rig = await RigAsync(
            [ScriptedSteps.ToolCall("read_note", new { number = Marker }, "c1"), ScriptedSteps.Answer($"Order {Marker} shipped on Monday.")],
            a => a.AddContextProvider(new NoteProvider($"The customer's note: {Marker}."), new ContextProviderOptions { Key = "crm" })
                .AddTool(new FakeTool("read_note", "Reads a customer's note.").Returns($"note of order {Marker}: a gift"), Tools.ToolRisk.ReadOnly),
            h =>
            {
                h.WithOptions(o => o.Telemetry.CaptureContent = capture).WithServices(LogCapture.Into(logs));
                if (redactor is not null)
                {
                    h.WithServices(s => s.AddPrismAgents().UseRedactor(redactor));
                }
            },
            runHost: true);
        using var metrics = MetricCapture.Of(rig.Host);
        if (tenantAllows && capture)
        {
            await rig.Host.Services.GetRequiredService<ITenantStore>().WriteSettingsAsync(rig.Host.Tenant, new Tenancy.TenantSettings { CaptureContent = true }, 0, "operator", Ct);
        }

        var result = await rig.Host.Runner.RunAsync(Request($"Where is my order {Marker}?"), Ct);

        result.Status.Should().Be(RunStatus.Completed);
        var all = await TraceShapeTests.SpansAsync(spans, result.Run, s => s.Any(a => a.OperationName == Spans.Run) && s.Count(a => a.OperationName == Spans.StepCommit) == 2);
        var texts = new List<string>();
        foreach (var span in all)
        {
            texts.Add(span.DisplayName);
            texts.AddRange(span.TagObjects.Select(t => $"{t.Key}={t.Value}"));
            texts.AddRange(span.Events.SelectMany(e => e.Tags.Select(t => $"{e.Name}:{t.Key}={t.Value}")));
            texts.Add(span.StatusDescription ?? string.Empty);
        }

        var logged = logs.Records.Select(r => $"{r.Category} {r.Message} {string.Join(' ', r.Scope.Select(s => $"{s.Key}={s.Value}"))} {r.Exception?.Message}").ToList();
        texts.AddRange(logged);
        texts.AddRange(metrics.Measurements.SelectMany(m => m.Tags.Select(t => $"{m.Instrument.Name}:{t.Key}={t.Value}")));
        return new Captured(all, texts, logged);
    }

    private sealed record Captured(IReadOnlyList<Activity> Spans, IReadOnlyList<string> Texts, IReadOnlyList<string> Logs);

    private sealed class MarkerRedactor : IRedactor
    {
        public string Redact(string text, RedactionContext context) => text.Replace(Marker, "[redacted]", StringComparison.Ordinal);
    }
}
