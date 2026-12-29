using System.Diagnostics;
using PrismRag.Infrastructure.Security;
using PrismRag.Infrastructure.Telemetry;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Tests.Telemetry;

// Received from Prism-RAG C3.5 (2026-12-27): taken out of Telemetry/TelemetryProcessorsTests.cs with the trace export.

public sealed class TraceExportTargetTests
{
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
}
