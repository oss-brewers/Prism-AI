using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Prism.Agents.Diagnostics;

namespace Prism.Agents.OpenTelemetry;

/// <summary>Adds Prism-Agents' telemetry to a host's OpenTelemetry (design 11, section 1; OBS-5, PLT-10): the activity source and the meter
/// <c>Prism.Agents</c>, which carry the framework's instrumentation too, and the service name <c>prism-agents</c> in the namespace <c>prism</c> when
/// the host has chosen no service name. It adds no exporter, no processor and no reader: telemetry leaves the process only through an exporter
/// that the operator configured.</summary>
public static class PrismAgentsOpenTelemetryExtensions
{
    /// <summary>The resource attribute of the service's name.</summary>
    public const string ServiceNameAttribute = "service.name";

    /// <summary>The resource attribute of the service's namespace.</summary>
    public const string ServiceNamespaceAttribute = "service.namespace";

    /// <summary>Subscribes the tracer provider to Prism-Agents' activity source.</summary>
    /// <param name="builder">The tracer provider's builder.</param>
    /// <returns>The builder.</returns>
    public static TracerProviderBuilder AddPrismAgentsInstrumentation(this TracerProviderBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddSource(PrismAgentsTelemetry.Name);
    }

    /// <summary>Subscribes the meter provider to Prism-Agents' meter.</summary>
    /// <param name="builder">The meter provider's builder.</param>
    /// <returns>The builder.</returns>
    public static MeterProviderBuilder AddPrismAgentsInstrumentation(this MeterProviderBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        return builder.AddMeter(PrismAgentsTelemetry.Name);
    }

    /// <summary>Adds Prism-Agents' source and meter to the host's tracer and meter providers, and names the service <c>prism-agents</c> in the
    /// namespace <c>prism</c> unless the host has named it, by <c>AddService</c> before or after this call or by <c>OTEL_SERVICE_NAME</c>. It
    /// adds no exporter.</summary>
    /// <param name="builder">The host's OpenTelemetry, as <c>services.AddOpenTelemetry()</c> returns it.</param>
    /// <returns>The builder.</returns>
    public static IOpenTelemetryBuilder AddPrismAgentsTelemetry(this IOpenTelemetryBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.ConfigureResource(resource =>
        {
            if (!HasServiceName(resource))
            {
                resource.AddDetector(new ServiceDetector());
            }
        });
        builder.WithTracing(tracing => tracing.AddPrismAgentsInstrumentation());
        builder.WithMetrics(metrics => metrics.AddPrismAgentsInstrumentation());
        return builder;
    }

    // Whether the resource as configured so far names the service: anything but the SDK's default, unknown_service. A name the host gives after
    // this call wins over the detector, since a later attribute replaces an earlier one.
    private static bool HasServiceName(ResourceBuilder resource)
    {
        try
        {
            var name = resource.Build().Attributes.FirstOrDefault(a => a.Key == ServiceNameAttribute).Value as string;
            return name is not null && !name.StartsWith("unknown_service", StringComparison.Ordinal);
        }
        catch (Exception exception) when (exception is InvalidOperationException or NotSupportedException)
        {
            return false;
        }
    }

    private sealed class ServiceDetector : IResourceDetector
    {
        public Resource Detect() => new(
        [
            new KeyValuePair<string, object>(ServiceNameAttribute, PrismAgentsTelemetry.ServiceName),
            new KeyValuePair<string, object>(ServiceNamespaceAttribute, PrismAgentsTelemetry.ServiceNamespace),
        ]);
    }
}
