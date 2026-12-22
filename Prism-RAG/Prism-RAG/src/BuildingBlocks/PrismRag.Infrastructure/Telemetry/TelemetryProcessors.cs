using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Logs;
using PrismRag.Infrastructure.Security;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Telemetry;

/// <summary>The attributes Prism-RAG adds to spans and log records.</summary>
public static class TelemetryAttributes
{
    /// <summary>The workspace the work belongs to, on every span and log record made inside a workspace scope.</summary>
    public const string Workspace = "prismrag.workspace.id";

    /// <summary>The attribute that makes a span a generative-AI span (an operation such as <c>chat</c> or <c>embeddings</c>).</summary>
    public const string GenAiOperation = "gen_ai.operation.name";
}

/// <summary>
/// Sees every span before it is exported (design document 07, section 7): on start, tags it with the workspace of the
/// ambient scope (<see cref="TelemetryAttributes.Workspace"/>); on end, masks in its attributes and status every value the
/// secret store revealed in this process, as the logs are masked.
/// </summary>
/// <param name="redactor">The values revealed in this process.</param>
public sealed class SpanEnrichmentProcessor(SecretRedactor redactor) : BaseProcessor<Activity>
{
    /// <inheritdoc />
    public override void OnStart(Activity data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (WorkspaceScope.CurrentWorkspace is { } workspace && data.GetTagItem(TelemetryAttributes.Workspace) is null)
        {
            data.SetTag(TelemetryAttributes.Workspace, workspace.ToString());
        }
    }

    /// <inheritdoc />
    public override void OnEnd(Activity data)
    {
        ArgumentNullException.ThrowIfNull(data);
        List<KeyValuePair<string, string>>? masked = null;
        foreach (var tag in data.TagObjects)
        {
            if (tag.Value is string text && redactor.Holds(text))
            {
                (masked ??= []).Add(new(tag.Key, redactor.Redact(text)));
            }
        }

        foreach (var (key, value) in masked ?? [])
        {
            data.SetTag(key, value);
        }

        if (data.StatusDescription is { } description && redactor.Holds(description))
        {
            data.SetStatus(data.Status, redactor.Redact(description));
        }
    }
}

/// <summary>Adds the workspace of the ambient scope to every log record made inside one (NFR-OBS-005).</summary>
public sealed class LogEnrichmentProcessor : BaseProcessor<LogRecord>
{
    /// <inheritdoc />
    public override void OnEnd(LogRecord data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (WorkspaceScope.CurrentWorkspace is not { } workspace)
        {
            return;
        }

        var attributes = data.Attributes;
        if (attributes is not null && attributes.Any(attribute => attribute.Key == TelemetryAttributes.Workspace))
        {
            return;
        }

        var enriched = new List<KeyValuePair<string, object?>>((attributes?.Count ?? 0) + 1);
        if (attributes is not null)
        {
            enriched.AddRange(attributes);
        }

        enriched.Add(new(TelemetryAttributes.Workspace, workspace.ToString()));
        data.Attributes = enriched;
    }
}

/// <summary>
/// Forwards each generative-AI span of a workspace that registered its own OTLP endpoint (FR-ADM-009, design document 07,
/// section 7.3) to that endpoint, and nothing else: no other workspace's span, and no span that is not a model, agent or
/// tool operation. It hands the span to the workspace's batch and returns; an endpoint that is slow or down never holds
/// up the work that made the span.
/// </summary>
/// <param name="registry">The workspaces' exporters.</param>
public sealed class WorkspaceTraceExportProcessor(WorkspaceTraceExportRegistry registry) : BaseProcessor<Activity>
{
    /// <inheritdoc />
    public override void OnEnd(Activity data)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (registry.IsEmpty
            || data.GetTagItem(TelemetryAttributes.GenAiOperation) is null
            || data.GetTagItem(TelemetryAttributes.Workspace) is not string named
            || !WorkspaceId.TryParse(named, out var workspace))
        {
            return;
        }

        registry.Forward(workspace, data, ParentProvider);
    }
}

/// <summary>
/// The resources of a host as gauges (meter <c>PrismRag.Host</c>): its working set and the memory it may use, which the
/// memory alert compares, and the free and total space of the disk its temporary files go to, which the disk alert
/// compares.
/// </summary>
public sealed class HostResourceMetrics : IDisposable
{
    private readonly Meter _meter = new(TelemetryCatalog.HostMeter);

    /// <summary>Creates the gauges.</summary>
    public HostResourceMetrics()
    {
        var temp = Path.GetTempPath();
        var path = new KeyValuePair<string, object?>("path", "temp");
        _meter.CreateObservableGauge("prismrag.host.memory.used", () => Environment.WorkingSet, "By", "The host process's working set.");
        _meter.CreateObservableGauge("prismrag.host.memory.limit", () => GC.GetGCMemoryInfo().TotalAvailableMemoryBytes, "By", "The memory the process may use.");
        _meter.CreateObservableGauge("prismrag.host.disk.available", () => Disk(temp, drive => drive.AvailableFreeSpace, path), "By", "The free space of the disk of the temporary files.");
        _meter.CreateObservableGauge("prismrag.host.disk.capacity", () => Disk(temp, drive => drive.TotalSize, path), "By", "The size of the disk of the temporary files.");
    }

    /// <inheritdoc />
    public void Dispose() => _meter.Dispose();

    private static IEnumerable<Measurement<long>> Disk(string folder, Func<DriveInfo, long> read, KeyValuePair<string, object?> path)
    {
        long value;
        try
        {
            value = read(new DriveInfo(folder));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            // A disk that cannot be read is not measured.
            yield break;
        }

        yield return new Measurement<long>(value, path);
    }
}

/// <summary>Creates <see cref="HostResourceMetrics"/> when the host starts, so that its gauges exist.</summary>
/// <param name="metrics">The gauges.</param>
internal sealed class HostResourceMetricsActivation(HostResourceMetrics metrics) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        GC.KeepAlive(metrics);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
