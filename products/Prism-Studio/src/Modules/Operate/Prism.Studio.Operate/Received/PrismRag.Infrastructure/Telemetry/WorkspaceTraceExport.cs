using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net.Http.Headers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OpenTelemetry;
using OpenTelemetry.Exporter;
using OpenTelemetry.Resources;
using OpenTelemetry.Trace;
using PrismRag.Infrastructure.Http;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Telemetry;

/// <summary>How the spans of the workspaces' own endpoints are sent, under <c>Prism:Rag:Telemetry:TraceExport</c>.</summary>
public sealed class WorkspaceTraceExportOptions
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Rag:Telemetry:TraceExport";

    /// <summary>How long a span waits for its batch before the batch is sent.</summary>
    public TimeSpan ExportInterval { get; set; } = TimeSpan.FromSeconds(5);

    /// <summary>How many spans of one workspace wait to be sent before new ones are dropped.</summary>
    public int MaxQueueSize { get; set; } = 2048;

    /// <summary>How long one send, or the test of an endpoint, may take.</summary>
    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// A workspace's own OTLP endpoint: the address its spans are posted to (OTLP over HTTP with protobuf) and the headers
/// sent with them, such as a key of the receiving service. The headers are secrets: <see cref="ToString"/> never shows them.
/// </summary>
public sealed class TraceExportTarget
{
    /// <summary>The path of the traces under an OTLP base address.</summary>
    public const string TracesPath = "v1/traces";

    /// <summary>Creates the target.</summary>
    /// <param name="endpoint">The address as given: an OTLP base address, or the full address of its traces.</param>
    /// <param name="headers">The headers sent with each request.</param>
    public TraceExportTarget(Uri endpoint, IReadOnlyDictionary<string, string> headers)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        ArgumentNullException.ThrowIfNull(headers);
        Endpoint = endpoint;
        Headers = headers;
        TracesEndpoint = TracesOf(endpoint);
    }

    /// <summary>The address as given.</summary>
    public Uri Endpoint { get; }

    /// <summary>The address the spans are posted to: <see cref="Endpoint"/>, with <c>/v1/traces</c> added unless it ends with it.</summary>
    public Uri TracesEndpoint { get; }

    /// <summary>The headers sent with each request.</summary>
    public IReadOnlyDictionary<string, string> Headers { get; }

    /// <summary>The address the spans of a base address are posted to, as OTLP over HTTP defines it.</summary>
    public static Uri TracesOf(Uri endpoint)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        var path = endpoint.AbsolutePath.TrimEnd('/');
        return path.EndsWith("/" + TracesPath, StringComparison.OrdinalIgnoreCase)
            ? endpoint
            : new UriBuilder(endpoint) { Path = path + "/" + TracesPath }.Uri;
    }

    /// <summary>True when the other target sends to the same address with the same headers.</summary>
    public bool SameAs(TraceExportTarget? other) =>
        other is not null
        && Uri.Compare(TracesEndpoint, other.TracesEndpoint, UriComponents.AbsoluteUri, UriFormat.UriEscaped, StringComparison.Ordinal) == 0
        && Headers.Count == other.Headers.Count
        && Headers.All(header => other.Headers.TryGetValue(header.Key, out var value) && string.Equals(value, header.Value, StringComparison.Ordinal));

    /// <inheritdoc />
    public override string ToString() => $"{TracesEndpoint} (headers: {string.Join(", ", Headers.Keys)})";
}

/// <summary>What the test of an endpoint found.</summary>
/// <param name="Reachable">True when the endpoint accepted an empty export.</param>
/// <param name="Status">The HTTP status it answered with, when it answered.</param>
/// <param name="Error">Why the test failed, when it failed.</param>
public sealed record TraceExportProbe(bool Reachable, int? Status, string? Error);

/// <summary>
/// The exporters of the workspaces that registered their own OTLP endpoint (design document 07, section 7.3): one batch
/// and one OTLP exporter per workspace, made when its first span comes and replaced or closed when its registration
/// changes. Every request goes through the guarded HTTP client, which refuses private addresses unless the deployment
/// allows them; the deployment's own OTLP headers are never sent to a workspace's endpoint.
/// </summary>
public sealed partial class WorkspaceTraceExportRegistry(IGuardedHttpClientFactory clients, IOptions<WorkspaceTraceExportOptions> options, ILogger<WorkspaceTraceExportRegistry> logger) : IDisposable
{
    /// <summary>The purpose of the guarded clients the exporters use.</summary>
    public const string ClientPurpose = "trace-export";

    private readonly ConcurrentDictionary<WorkspaceId, WorkspaceExporter> _exporters = new();

    /// <summary>How the exporters send.</summary>
    internal WorkspaceTraceExportOptions Settings => options.Value;

    /// <summary>True when no workspace has an endpoint.</summary>
    public bool IsEmpty => _exporters.IsEmpty;

    /// <summary>The workspaces that have an endpoint.</summary>
    public IReadOnlyCollection<WorkspaceId> Workspaces => [.. _exporters.Keys];

    /// <summary>The target of a workspace, if it has one.</summary>
    public TraceExportTarget? TargetOf(WorkspaceId workspace) => _exporters.TryGetValue(workspace, out var exporter) ? exporter.Target : null;

    /// <summary>Sets the endpoint of a workspace; an unchanged one keeps its exporter.</summary>
    public void Set(WorkspaceId workspace, TraceExportTarget target)
    {
        ArgumentNullException.ThrowIfNull(target);
        WorkspaceExporter? replaced = null;
        _exporters.AddOrUpdate(
            workspace,
            _ => new WorkspaceExporter(workspace, target, this),
            (_, current) =>
            {
                if (current.Target.SameAs(target))
                {
                    return current;
                }

                replaced = current;
                return new WorkspaceExporter(workspace, target, this);
            });
        Close(replaced);
    }

    /// <summary>Removes the endpoint of a workspace; the spans already queued are still sent.</summary>
    public void Remove(WorkspaceId workspace)
    {
        if (_exporters.TryRemove(workspace, out var removed))
        {
            // Closing flushes what is queued, which may wait on the endpoint: never on the caller's time.
            _ = Task.Run(removed.Dispose);
        }
    }

    /// <summary>Makes the registry hold exactly these endpoints.</summary>
    public void Replace(IReadOnlyDictionary<WorkspaceId, TraceExportTarget> targets)
    {
        ArgumentNullException.ThrowIfNull(targets);
        foreach (var (workspace, target) in targets)
        {
            Set(workspace, target);
        }

        foreach (var workspace in _exporters.Keys.Where(workspace => !targets.ContainsKey(workspace)).ToList())
        {
            Remove(workspace);
        }
    }

    /// <summary>
    /// Tests an endpoint: posts an empty export to it with its headers, as the exporter will, and says whether it was
    /// accepted. It never throws for the endpoint's sake.
    /// </summary>
    public async Task<TraceExportProbe> TestAsync(TraceExportTarget target, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(target);
        using var client = Client(target);
        client.Timeout = options.Value.Timeout;
        using var request = new HttpRequestMessage(HttpMethod.Post, target.TracesEndpoint) { Content = new ByteArrayContent([]) };
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/x-protobuf");
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            var status = (int)response.StatusCode;
            return response.IsSuccessStatusCode
                ? new TraceExportProbe(true, status, null)
                : new TraceExportProbe(false, status, $"The endpoint answered {status}.");
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or TimeoutException or Abstractions.Errors.PortException && !cancellationToken.IsCancellationRequested)
        {
            return new TraceExportProbe(false, null, $"The endpoint could not be reached: {failure.Message}");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        foreach (var workspace in _exporters.Keys.ToList())
        {
            if (_exporters.TryRemove(workspace, out var exporter))
            {
                exporter.Dispose();
            }
        }
    }

    /// <summary>Hands a span to its workspace's batch, when the workspace has an endpoint.</summary>
    internal void Forward(WorkspaceId workspace, Activity span, BaseProvider? host)
    {
        if (!_exporters.TryGetValue(workspace, out var exporter))
        {
            return;
        }

        try
        {
            exporter.Processor(host).OnEnd(span);
        }
        catch (Exception failure) when (failure is ArgumentException or InvalidOperationException or NotSupportedException or UriFormatException)
        {
            // An exporter that cannot be made is reported once, and the work goes on.
            if (exporter.ReportFailure())
            {
                LogExporterFailed(logger, workspace, failure.GetType().Name);
            }
        }
    }

    // A client of the guarded factory with the target's headers on every request; nothing of the deployment's own
    // OTLP configuration is added to it.
    private HttpClient Client(TraceExportTarget target)
    {
        var client = clients.CreateClient(ClientPurpose);
        foreach (var (name, value) in target.Headers)
        {
            client.DefaultRequestHeaders.TryAddWithoutValidation(name, value);
        }

        return client;
    }

    private static void Close(WorkspaceExporter? exporter)
    {
        if (exporter is not null)
        {
            // Closing flushes what is queued, which may wait on the endpoint: never on the caller's time.
            _ = Task.Run(exporter.Dispose);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The trace export of workspace {Workspace} could not be started ({Failure}); its spans are not forwarded")]
    private static partial void LogExporterFailed(ILogger logger, WorkspaceId workspace, string failure);

    /// <summary>One workspace's batch and exporter, made on its first span, under the resource of the host's own spans.</summary>
    private sealed class WorkspaceExporter(WorkspaceId workspace, TraceExportTarget target, WorkspaceTraceExportRegistry owner) : IDisposable
    {
        private readonly Lock _lock = new();
        private TracerProvider? _provider;
        private BaseProcessor<Activity>? _processor;
        private int _failures;
        private bool _disposed;

        public TraceExportTarget Target { get; } = target;

        public bool ReportFailure() => Interlocked.Increment(ref _failures) == 1;

        public BaseProcessor<Activity> Processor(BaseProvider? host)
        {
            if (Volatile.Read(ref _processor) is { } made)
            {
                return made;
            }

            lock (_lock)
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                if (_processor is not null)
                {
                    return _processor;
                }

                var settings = owner.Settings;
                var exporterOptions = new OtlpExporterOptions
                {
                    Endpoint = Target.TracesEndpoint,
                    Protocol = OtlpExportProtocol.HttpProtobuf,
                    TimeoutMilliseconds = (int)settings.Timeout.TotalMilliseconds,
                    HttpClientFactory = () => owner.Client(Target),
                };

                // The options read the deployment's OTEL_EXPORTER_OTLP_HEADERS, which are for the deployment's collector only.
                exporterOptions.Headers = null;
                var processor = new BatchActivityExportProcessor(
                    new OtlpTraceExporter(exporterOptions),
                    maxQueueSize: settings.MaxQueueSize,
                    scheduledDelayMilliseconds: (int)settings.ExportInterval.TotalMilliseconds,
                    exporterTimeoutMilliseconds: (int)settings.Timeout.TotalMilliseconds,
                    maxExportBatchSize: Math.Min(512, settings.MaxQueueSize));
                var attributes = (host?.GetResource() ?? Resource.Empty).Attributes
                    .Where(attribute => attribute.Key != TelemetryAttributes.Workspace)
                    .Append(new KeyValuePair<string, object>(TelemetryAttributes.Workspace, workspace.ToString()));

                // A provider of its own, which listens to no source, gives the exporter its resource and owns the batch.
                _provider = Sdk.CreateTracerProviderBuilder()
                    .SetResourceBuilder(ResourceBuilder.CreateEmpty().AddAttributes(attributes))
                    .AddProcessor(processor)
                    .Build();
                Volatile.Write(ref _processor, processor);
                return processor;
            }
        }

        public void Dispose()
        {
            lock (_lock)
            {
                _disposed = true;
                _provider?.Dispose();
                _provider = null;
            }
        }
    }
}
