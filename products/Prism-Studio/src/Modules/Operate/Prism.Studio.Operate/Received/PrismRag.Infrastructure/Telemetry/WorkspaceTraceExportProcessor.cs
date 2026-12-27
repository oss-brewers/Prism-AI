using System.Diagnostics;
using System.Diagnostics.Metrics;
using Microsoft.Extensions.Hosting;
using OpenTelemetry;
using OpenTelemetry.Logs;
using PrismRag.Infrastructure.Security;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Telemetry;

// Received from Prism-RAG C3.5 (2026-12-27): taken out of Telemetry/TelemetryProcessors.cs with the workspaces' trace export.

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
