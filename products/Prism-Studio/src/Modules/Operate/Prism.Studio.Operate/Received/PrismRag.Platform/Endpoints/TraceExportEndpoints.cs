using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Infrastructure.Api;
using PrismRag.Platform.Application;
using PrismRag.Platform.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Endpoints;

/// <summary>
/// <c>/api/v1/workspaces/{workspaceId}/trace-export</c> (WP-9.8, FR-ADM-009): a workspace's own OTLP endpoint for its
/// generative-AI spans, read with its headers masked, set, removed and tested; its owners and admins manage it, and each
/// change is audited.
/// </summary>
internal sealed class TraceExportEndpointModule : IEndpointModule
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var export = endpoints.MapApiGroup("workspaces/{workspaceId}/trace-export", "Workspaces").Protected();
        export.MapGet("/", async (string workspaceId, TraceExportService service, HttpContext context) =>
                WorkspaceId.TryParse(workspaceId, out var workspace) ? (await service.GetAsync(workspace, context.RequestAborted).ConfigureAwait(false)).ToHttpResult() : NotFound())
            .WithName("GetTraceExport").Produces<TraceExportResponse>().RequirePermission(Permission.ManageIntegrations);
        export.MapPut("/", async (string workspaceId, SetTraceExportRequest request, TraceExportService service, HttpContext context) =>
                WorkspaceId.TryParse(workspaceId, out var workspace) ? (await service.SetAsync(workspace, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult() : NotFound())
            .WithName("SetTraceExport").Produces<TraceExportResponse>().RequirePermission(Permission.ManageIntegrations).Audited("trace_export.set", "workspace", "workspaceId");
        export.MapDelete("/", async (string workspaceId, TraceExportService service, HttpContext context) =>
                WorkspaceId.TryParse(workspaceId, out var workspace)
                    ? await service.DeleteAsync(workspace, context.RequestAborted).ConfigureAwait(false) is { IsFailure: true } failed ? failed.Error.ToProblem() : Results.NoContent()
                    : NotFound())
            .WithName("DeleteTraceExport").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.ManageIntegrations).Audited("trace_export.delete", "workspace", "workspaceId");
        export.MapPost("/test", async (string workspaceId, TraceExportService service, HttpContext context) =>
                WorkspaceId.TryParse(workspaceId, out var workspace) ? (await service.TestAsync(workspace, context.RequestAborted).ConfigureAwait(false)).ToHttpResult() : NotFound())
            .WithName("TestTraceExport").Produces<TraceExportTestResponse>().RequirePermission(Permission.ManageIntegrations).Audited("trace_export.test", "workspace", "workspaceId");
    }

    private static IResult NotFound() => SharedKernel.Error.NotFound(TraceExportErrorCodes.NotFound, "The workspace has no trace export endpoint.").ToProblem();
}
