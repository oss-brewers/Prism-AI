using System.Diagnostics;
using System.Text.Json;
using OpenTelemetry;
using OpenTelemetry.Metrics;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using Prism.Studio.Telemetry;

namespace Prism.Studio.Host;

/// <summary>The host's telemetry (L11, section 5): Studio's sources and meter, with the components' and ASP.NET Core's, exported over OTLP when
/// an endpoint is configured (<c>OTEL_EXPORTER_OTLP_ENDPOINT</c>, or <c>Prism:Studio:Telemetry:Otlp:Endpoint</c>). Two settings serve a deployment
/// without a collector and the end-to-end suite: <c>JsonLogs</c> writes the logs as JSON lines with their scopes, and <c>LogSpans</c> writes each
/// finished span of the suite as a log line of the category <see cref="SpanLog.Category"/>.</summary>
public static class StudioHostTelemetry
{
    /// <summary>The section.</summary>
    public const string Section = "Prism:Studio:Telemetry";

    /// <summary>The prefix of the activity sources of the suite: Studio's and its components'.</summary>
    public const string SuitePrefix = "Prism.";

    /// <summary>Adds the telemetry the configuration asks for.</summary>
    public static void AddStudioTelemetry(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var section = builder.Configuration.GetSection(Section);
        if (section.GetValue<bool>("JsonLogs"))
        {
            builder.Logging.ClearProviders();
            builder.Logging.AddJsonConsole(o =>
            {
                o.IncludeScopes = true;
                o.UseUtcTimestamp = true;
                o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
            });
        }

        if (section.GetValue<bool>("LogSpans"))
        {
            builder.Services.AddHostedService<SpanLog>();
        }

        var endpoint = builder.Configuration["OTEL_EXPORTER_OTLP_ENDPOINT"] ?? section["Otlp:Endpoint"];
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return;
        }

        builder.Services.AddOpenTelemetry()
            .ConfigureResource(r => r.AddService(StudioTelemetry.ServiceName, StudioTelemetry.ServiceNamespace))
            .WithTracing(t => t.AddSource([.. StudioTelemetry.SourceNames, "Microsoft.AspNetCore", "Prism.Agents*", "Prism.Gateway*", "Prism.Workflows*"]))
            .WithMetrics(m => m.AddMeter(StudioTelemetry.Meter.Name, "Prism.Agents*", "Prism.Gateway*", "Prism.Workflows*"))
            .UseOtlpExporter(OpenTelemetry.Exporter.OtlpExportProtocol.HttpProtobuf, new Uri(endpoint));
    }
}

/// <summary>Writes each finished span of the suite's sources as one log line: its name, its source, its trace, its parent, the traces it links to,
/// its start and its attributes. A span's
/// attributes hold no content by the rule of L11, section 5, so neither does the line; <c>LogContentTests</c> holds the rule.</summary>
public sealed partial class SpanLog(ILoggerFactory loggers) : IHostedService, IDisposable
{
    /// <summary>The category of the lines.</summary>
    public const string Category = "Prism.Studio.Spans";

    private readonly ILogger _logger = loggers.CreateLogger(Category);
    private ActivityListener? _listener;

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith(StudioHostTelemetry.SuitePrefix, StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = Write,
        };
        ActivitySource.AddActivityListener(_listener);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StopAsync(CancellationToken cancellationToken)
    {
        _listener?.Dispose();
        _listener = null;
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public void Dispose() => _listener?.Dispose();

    private void Write(Activity activity)
    {
        var tags = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var (key, value) in activity.EnumerateTagObjects())
        {
            tags[key] = Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture);
        }

        // The span's place in its trace, its start and the traces it links to: what the trace-shape suite (STU-OBS-1) and the overhead of an app
        // (STU-PERF-4) read from a deployment without a collector.
        var parent = activity.ParentSpanId == default ? string.Empty : activity.ParentSpanId.ToString();
        var links = string.Join(',', activity.Links.Select(l => l.Context.TraceId.ToString()));
        LogSpan(_logger, activity.OperationName, activity.Source.Name, activity.TraceId.ToString(), activity.SpanId.ToString(), parent, links,
            new DateTimeOffset(activity.StartTimeUtc, TimeSpan.Zero).ToString("O", System.Globalization.CultureInfo.InvariantCulture), activity.Status.ToString(), activity.Duration.TotalMilliseconds,
            JsonSerializer.Serialize(tags));
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information,
        Message = "Span {Span} of {Source} in trace {Trace} (span {SpanId}, parent {ParentId}, links {Links}) from {Start}: {Status} in {Milliseconds} ms; attributes {Attributes}")]
    private static partial void LogSpan(ILogger logger, string span, string source, string trace, string spanId, string parentId, string links, string start, string status,
        double milliseconds, string attributes);
}
