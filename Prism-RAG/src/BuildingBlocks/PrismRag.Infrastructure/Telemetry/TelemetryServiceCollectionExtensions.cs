using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenTelemetry.Logs;
using OpenTelemetry.Trace;
using PrismRag.Infrastructure.Http;
using PrismRag.Infrastructure.Security;

namespace PrismRag.Infrastructure.Telemetry;

/// <summary>The registration of Prism-RAG's own part of the telemetry pipeline.</summary>
public static class TelemetryServiceCollectionExtensions
{
    /// <summary>
    /// Adds the processors every span and log record passes before it is exported (the workspace attribute, the masking
    /// of revealed secrets, the forwarding to the workspaces' own endpoints) and the host's resource gauges. A host calls
    /// it before it adds its exporters, so that an exporter sees each span after the processors; calling it again does
    /// nothing.
    /// </summary>
    public static IServiceCollection AddPrismRagTelemetry(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(WorkspaceTraceExportRegistry)))
        {
            return services;
        }

        services.AddPrismRagSecretRedaction();
        services.AddGuardedHttp(configuration);
        services.AddOptions<WorkspaceTraceExportOptions>().Bind(configuration.GetSection(WorkspaceTraceExportOptions.Section))
            .Validate(options => options.ExportInterval > TimeSpan.Zero && options.Timeout > TimeSpan.Zero && options.MaxQueueSize >= 1, $"{WorkspaceTraceExportOptions.Section}: the interval and the timeout are longer than zero, and the queue holds a span at least.")
            .ValidateOnStart();
        services.AddSingleton<WorkspaceTraceExportRegistry>();
        services.TryAddSingleton<HostResourceMetrics>();
        services.AddHostedService<HostResourceMetricsActivation>();
        services.ConfigureOpenTelemetryTracerProvider(tracing => tracing
            .AddProcessor(provider => new SpanEnrichmentProcessor(provider.GetRequiredService<SecretRedactor>()))
            .AddProcessor(provider => new WorkspaceTraceExportProcessor(provider.GetRequiredService<WorkspaceTraceExportRegistry>())));
        services.ConfigureOpenTelemetryLoggerProvider(logging => logging.AddProcessor(new LogEnrichmentProcessor()));
        return services;
    }
}
