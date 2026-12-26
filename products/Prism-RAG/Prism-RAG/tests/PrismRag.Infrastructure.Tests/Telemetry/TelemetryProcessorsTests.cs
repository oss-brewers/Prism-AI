using System.Diagnostics;
using PrismRag.Infrastructure.Security;
using PrismRag.Infrastructure.Telemetry;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Tests.Telemetry;

/// <summary>
/// The processors every span passes before it is exported (WP-9.8): the workspace of the ambient scope, the masking of
/// revealed secrets, and the target of a workspace's trace export, which never shows its headers.
/// </summary>
[Trait("Category", "Unit")]
public sealed class TelemetryProcessorsTests
{
    private const string SourceName = "Prism.Rag.Tests.Telemetry";

    private static readonly ActivitySource _source = new(SourceName);

    [Fact]
    public void A_span_started_in_a_workspace__carries_the_workspace()
    {
        using var listener = Listen();
        using var processor = new SpanEnrichmentProcessor(new SecretRedactor(TimeProvider.System));
        var workspace = WorkspaceId.New();
        using (WorkspaceScope.Begin(workspace))
        {
            using var inside = _source.StartActivity("inside")!;
            processor.OnStart(inside);
            inside.GetTagItem(TelemetryAttributes.Workspace).Should().Be(workspace.ToString());
        }

        using var outside = _source.StartActivity("outside")!;
        processor.OnStart(outside);
        outside.GetTagItem(TelemetryAttributes.Workspace).Should().BeNull();
    }

    [Fact]
    public void A_revealed_secret__is_masked_in_the_attributes_and_status_of_a_span()
    {
        using var listener = Listen();
        var redactor = new SecretRedactor(TimeProvider.System);
        redactor.Register("provider-credential-value-61");
        using var processor = new SpanEnrichmentProcessor(redactor);
        using var span = _source.StartActivity("call")!;
        span.SetTag("error.message", "Refused key provider-credential-value-61 for this model");
        span.SetTag("http.response.status_code", 401);
        span.SetStatus(ActivityStatusCode.Error, "The key provider-credential-value-61 was refused");

        processor.OnEnd(span);

        span.GetTagItem("error.message").Should().Be($"Refused key {SecretRedactor.Mask} for this model");
        span.GetTagItem("http.response.status_code").Should().Be(401);
        span.StatusDescription.Should().NotContain("provider-credential-value-61");
        span.Status.Should().Be(ActivityStatusCode.Error);
    }

    [Theory]
    [InlineData("https://collector.example.com", "https://collector.example.com/v1/traces")]
    [InlineData("https://collector.example.com/", "https://collector.example.com/v1/traces")]
    [InlineData("https://cloud.example.com/api/public/otel", "https://cloud.example.com/api/public/otel/v1/traces")]
    [InlineData("https://cloud.example.com/api/public/otel/v1/traces", "https://cloud.example.com/api/public/otel/v1/traces")]
    public void The_traces_address__is_the_base_address_with_the_traces_path(string endpoint, string traces) =>
        TraceExportTarget.TracesOf(new Uri(endpoint)).ToString().Should().Be(traces);

    [Fact]
    public void A_target__never_shows_its_headers_and_compares_by_address_and_headers()
    {
        var target = new TraceExportTarget(new Uri("https://collector.example.com"), new Dictionary<string, string> { ["X-Collector-Key"] = "collector-header-value-17" });

        target.ToString().Should().Contain("X-Collector-Key").And.NotContain("collector-header-value-17");
        target.SameAs(new TraceExportTarget(new Uri("https://collector.example.com/v1/traces"), new Dictionary<string, string> { ["X-Collector-Key"] = "collector-header-value-17" })).Should().BeTrue();
        target.SameAs(new TraceExportTarget(new Uri("https://collector.example.com"), new Dictionary<string, string> { ["X-Collector-Key"] = "another-value-of-the-header" })).Should().BeFalse();
        target.SameAs(null).Should().BeFalse();
    }

    private static ActivityListener Listen()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
        };
        ActivitySource.AddActivityListener(listener);
        return listener;
    }
}
