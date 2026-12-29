using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;

namespace PrismRag.ServiceDefaults;

/// <summary>
/// What every host of Prism-RAG does the same way: telemetry, health endpoints, service discovery and
/// resilient outgoing HTTP. A host calls <see cref="AddServiceDefaults{TBuilder}"/> on its builder and
/// <see cref="MapDefaultEndpoints"/> on its application.
/// </summary>
public static class ServiceDefaultsExtensions
{
    /// <summary>The path of the liveness endpoint: the process is up.</summary>
    public const string LivenessPath = "/health/live";

    /// <summary>The path of the readiness endpoint: the process can take work.</summary>
    public const string ReadinessPath = "/health/ready";

    /// <summary>The tag of a health check that belongs to liveness. Every other check counts for readiness only.</summary>
    public const string LiveTag = "live";

    /// <summary>Every activity source and meter of the product starts with this, plugins included.</summary>
    public const string TelemetryWildcard = "Prism.Rag.*";

    /// <summary>Prism Gateway's source and meter, which every model call passes through (C2.3).</summary>
    public const string GatewayTelemetry = "Prism.Gateway";

    /// <summary>The service name the hosts report, unless the deployment sets <c>OTEL_SERVICE_NAME</c> (the suite's names, C0.7).</summary>
    public const string ServiceName = "prism-rag";

    /// <summary>Adds telemetry, the default health checks, service discovery and resilient HTTP clients.</summary>
    public static TBuilder AddServiceDefaults<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.ConfigureOpenTelemetry();
        builder.AddDefaultHealthChecks();
        builder.Services.AddHostedService<LegacyConfigurationCheck>();

        builder.Services.AddServiceDiscovery();
        builder.Services.ConfigureHttpClientDefaults(http =>
        {
            http.AddStandardResilienceHandler();
            http.AddServiceDiscovery();
        });

        return builder;
    }

    /// <summary>
    /// Sets up logs, metrics and traces with OpenTelemetry. They are exported over OTLP when
    /// <c>OTEL_EXPORTER_OTLP_ENDPOINT</c> is set, which the Aspire dashboard and every collector use.
    /// </summary>
    public static TBuilder ConfigureOpenTelemetry<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Logging.AddOpenTelemetry(logging =>
        {
            logging.IncludeFormattedMessage = true;
            logging.IncludeScopes = true;
        });

        builder.Services.AddOpenTelemetry()

            // Each replica's series stay apart in a metrics store (the label instance), and each host's alerts name it,
            // unless the deployment names the instance itself.
            .ConfigureResource(resource =>
            {
                if (string.IsNullOrWhiteSpace(builder.Configuration["OTEL_SERVICE_NAME"]))
                {
                    resource.AddService(ServiceName);
                }

                if (builder.Configuration["OTEL_RESOURCE_ATTRIBUTES"]?.Contains("service.instance.id", StringComparison.Ordinal) != true)
                {
                    resource.AddAttributes([new KeyValuePair<string, object>("service.instance.id", Environment.MachineName)]);
                }
            })
            .WithMetrics(metrics => metrics
                .AddAspNetCoreInstrumentation()
                .AddHttpClientInstrumentation()
                .AddRuntimeInstrumentation()
                .AddMeter(TelemetryWildcard)
                .AddMeter(GatewayTelemetry))
            .WithTracing(tracing => tracing
                .AddSource(builder.Environment.ApplicationName)
                .AddSource(TelemetryWildcard)
                .AddSource(GatewayTelemetry)
                .AddAspNetCoreInstrumentation(options =>

                    // A probe every few seconds would bury the traces that matter.
                    options.Filter = context => !context.Request.Path.StartsWithSegments("/health", StringComparison.OrdinalIgnoreCase))
                .AddHttpClientInstrumentation(options =>

                    // An address can carry a credential in its path (a Telegram bot's token), which no trace keeps.
                    options.EnrichWithHttpRequestMessage = (activity, request) =>
                    {
                        if (request.RequestUri is { } uri && TelemetryRedaction.Url(uri) is var redacted && !string.Equals(redacted, uri.AbsoluteUri, StringComparison.Ordinal))
                        {
                            activity.SetTag("url.full", redacted);
                        }
                    }));

        if (!string.IsNullOrWhiteSpace(builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"]))
        {
            builder.Services.AddOpenTelemetry().UseOtlpExporter();
        }

        return builder;
    }

    /// <summary>Adds the liveness check. A host adds its own readiness checks beside it.</summary>
    public static TBuilder AddDefaultHealthChecks<TBuilder>(this TBuilder builder)
        where TBuilder : IHostApplicationBuilder
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.AddHealthChecks().AddCheck("self", () => HealthCheckResult.Healthy(), [LiveTag]);
        return builder;
    }

    /// <summary>
    /// Maps <c>/health/live</c>, which answers as long as the process runs, and <c>/health/ready</c>, which
    /// answers 200 only when every health check passes.
    /// </summary>
    public static WebApplication MapDefaultEndpoints(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);

        app.MapHealthChecks(LivenessPath, new HealthCheckOptions { Predicate = check => check.Tags.Contains(LiveTag) });
        app.MapHealthChecks(ReadinessPath);
        return app;
    }
}

/// <summary>What the traces of outbound calls leave out of an address.</summary>
public static partial class TelemetryRedaction
{
    /// <summary>
    /// An address as a trace records it: a credential that a service puts in the path (a Telegram bot's
    /// <c>bot{id}:{token}</c>) replaced, and the values of the query left out.
    /// </summary>
    public static string Url(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri)
        {
            return uri.ToString();
        }

        var path = BotToken().Replace(uri.AbsolutePath, "/bot{redacted}");
        var query = uri.Query.Length > 1 ? "?" + string.Join('&', uri.Query[1..].Split('&').Select(pair => pair.Split('=', 2)[0] + "=*")) : string.Empty;
        var redacted = $"{uri.Scheme}://{uri.Authority}{path}{query}";
        return path == uri.AbsolutePath && query == uri.Query ? uri.AbsoluteUri : redacted;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"/bot\d+:[A-Za-z0-9_-]+")]
    private static partial System.Text.RegularExpressions.Regex BotToken();
}
