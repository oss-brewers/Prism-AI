using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Trace;
using Prism.Agents.Diagnostics;
using Prism.Agents.OpenTelemetry;

namespace Prism.Agents.DocumentationTests.Snippets.Operations;

// The code of docs/operations/telemetry.md. Each region is shown on the page; the documentation build compares them.
internal static class Telemetry
{
    public static void WithThePackage(HostApplicationBuilder builder)
    {
        #region with-package
        builder.Services.AddOpenTelemetry()
            .AddPrismAgentsTelemetry();
        // Then your exporter, for example .UseOtlpExporter() from OpenTelemetry.Exporter.OpenTelemetryProtocol.
        #endregion
    }

    public static void ByName(HostApplicationBuilder builder)
    {
        #region by-name
        builder.Services.AddOpenTelemetry()
            .WithTracing(t => t.AddSource(PrismAgentsTelemetry.Name))
            .WithMetrics(m => m.AddMeter(PrismAgentsTelemetry.Name, "Prism.Agents.Stores.PostgreSql"));
        #endregion
    }
}
