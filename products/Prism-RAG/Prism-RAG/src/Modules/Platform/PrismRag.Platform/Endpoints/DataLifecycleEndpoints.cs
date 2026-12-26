using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Platform.Application;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Endpoints;

/// <summary>
/// The routes of WP-9.3: a workspace's quotas, retention and exports for its owners and admins
/// (<c>/api/v1/workspaces/{workspaceId}/quotas</c>, <c>…/retention</c>, <c>…/exports</c>), and for platform
/// administrators the quotas of any workspace (<c>/api/v1/admin/quotas/{workspace}</c>) and the deletion check
/// (<c>/api/v1/admin/deletion-check</c>).
/// </summary>
internal sealed class DataLifecycleEndpointModule : IEndpointModule
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var workspace = endpoints.MapApiGroup("workspaces/{workspaceId}", "Data lifecycle").Protected();
        workspace.MapGet("/quotas", QuotasAsync).WithName("GetWorkspaceQuotas").Produces<WorkspaceQuotasResponse>().RequirePermission(Permission.ViewUsage);
        workspace.MapGet("/retention", RetentionAsync).WithName("GetWorkspaceRetention").Produces<IReadOnlyList<RetentionSettingResponse>>().RequirePermission(Permission.ViewUsage);
        workspace.MapPut("/retention/{category}", SetRetentionAsync).WithName("SetWorkspaceRetention").Produces<IReadOnlyList<RetentionSettingResponse>>()
            .RequirePermission(Permission.ViewUsage).Audited("retention.change", "retention", "category");
        workspace.MapPost("/exports", StartExportAsync).WithName("ExportWorkspace").Produces<WorkspaceExportResponse>(StatusCodes.Status202Accepted)
            .RequirePermission(Permission.ViewUsage).Audited("workspace.export", "workspace", "workspaceId");
        workspace.MapGet("/exports", ListExportsAsync).WithName("ListWorkspaceExports").Produces<IReadOnlyList<WorkspaceExportResponse>>().RequirePermission(Permission.ViewUsage);
        workspace.MapGet("/exports/{exportId:guid}", GetExportAsync).WithName("GetWorkspaceExport").Produces<WorkspaceExportResponse>().RequirePermission(Permission.ViewUsage);
        workspace.MapGet("/exports/{exportId:guid}/download", DownloadExportAsync).WithName("DownloadWorkspaceExport").Produces(StatusCodes.Status200OK, contentType: "application/zip")
            .RequirePermission(Permission.ViewUsage).Audited("workspace.export_download", "workspace", "workspaceId");

        var admin = endpoints.MapApiGroup("admin", "Administration").Protected();
        admin.MapGet("/quotas/{workspace}", AdminQuotasAsync).WithName("GetAdminWorkspaceQuotas").Produces<WorkspaceQuotasResponse>().RequirePlatformAdmin("The quotas of a workspace.");
        admin.MapPut("/quotas/{workspace}/{kind}", SetQuotaAsync).WithName("SetWorkspaceQuota").Produces<WorkspaceQuotasResponse>()
            .RequirePlatformAdmin("Sets the limits of a quota of a workspace.").Audited("quota.change", "quota", "kind");
        admin.MapGet("/deletion-check", CheckDeletionAsync).WithName("CheckDeletion").Produces<DeletionReportResponse>().RequirePlatformAdmin("Checks that a deletion left no derived data behind.");
    }

    // The workspace the route names, which the permission filter resolved and the request acts in.
    private static WorkspaceId Current(string workspaceId, IWorkspaceContext workspace) =>
        workspace.Current ?? (WorkspaceId.TryParse(workspaceId, out var named) ? named : throw new InvalidOperationException("A route that requires a permission runs in a workspace."));

    private static async Task<IResult> QuotasAsync(string workspaceId, IWorkspaceContext workspace, IQuotaService quotas, HttpContext context) =>
        Results.Ok(await quotas.GetAsync(Current(workspaceId, workspace), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> RetentionAsync(string workspaceId, IWorkspaceContext workspace, WorkspaceRetention retention, HttpContext context) =>
        Results.Ok(await retention.ListAsync(Current(workspaceId, workspace), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> SetRetentionAsync(string workspaceId, string category, SetRetentionRequest request, IWorkspaceContext workspace, WorkspaceRetention retention, HttpContext context)
    {
        if (!RetentionPolicy.TryParse(category, out var parsed))
        {
            return Error.NotFound(DataLifecycleErrorCodes.UnknownCategory, $"No retention category is named {category}.").ToProblem();
        }

        var set = await retention.SetAsync(Current(workspaceId, workspace), parsed, request.Value, context.RequestAborted).ConfigureAwait(false);
        return set.IsFailure ? set.Error.ToProblem() : Results.Ok(await retention.ListAsync(Current(workspaceId, workspace), context.RequestAborted).ConfigureAwait(false));
    }

    private static async Task<IResult> StartExportAsync(string workspaceId, IWorkspaceContext workspace, WorkspaceExportService exports, HttpContext context)
    {
        var started = await exports.StartAsync(Current(workspaceId, workspace), context.RequestAborted).ConfigureAwait(false);
        return Results.Accepted($"/api/v1/operations/{started.OperationId}", started);
    }

    private static async Task<IResult> ListExportsAsync(string workspaceId, IWorkspaceContext workspace, WorkspaceExportService exports, HttpContext context) =>
        Results.Ok(await exports.ListAsync(Current(workspaceId, workspace), context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> GetExportAsync(string workspaceId, Guid exportId, IWorkspaceContext workspace, WorkspaceExportService exports, HttpContext context) =>
        (await exports.GetAsync(Current(workspaceId, workspace), exportId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DownloadExportAsync(string workspaceId, Guid exportId, IWorkspaceContext workspace, WorkspaceExportService exports, HttpContext context)
    {
        var opened = await exports.OpenAsync(Current(workspaceId, workspace), exportId, context.RequestAborted).ConfigureAwait(false);
        return opened.IsFailure ? opened.Error.ToProblem() : Results.File(opened.Value.Content, "application/zip", opened.Value.FileName);
    }

    private static async Task<IResult> AdminQuotasAsync(string workspace, QuotaAdministration quotas, HttpContext context) =>
        WorkspaceId.TryParse(workspace, out var target)
            ? Results.Ok(await quotas.GetAsync(target, context.RequestAborted).ConfigureAwait(false))
            : Error.NotFound(WorkspaceErrorCodes.NotFound, $"There is no workspace {workspace}.").ToProblem();

    private static async Task<IResult> SetQuotaAsync(string workspace, string kind, SetQuotaRequest request, QuotaAdministration quotas, HttpContext context)
    {
        if (!WorkspaceId.TryParse(workspace, out var target))
        {
            return Error.NotFound(WorkspaceErrorCodes.NotFound, $"There is no workspace {workspace}.").ToProblem();
        }

        if (!QuotaKinds.TryParse(kind, out var parsed))
        {
            return Error.NotFound(QuotaErrorCodes.UnknownKind, $"No quota is named {kind}.").ToProblem();
        }

        return (await quotas.SetAsync(target, parsed, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();
    }

    private static async Task<IResult> CheckDeletionAsync(string kind, string id, string workspace, string? dataset, DeletionCompletenessChecker checker, HttpContext context)
    {
        if (DeletionTargets.Parse(kind, id, workspace, dataset) is not { } target)
        {
            return new ValidationError([new("kind", "Name a kind (document, dataset or workspace), the id of what was deleted and its workspace; a document may name its dataset.")], DataLifecycleErrorCodes.InvalidTarget).ToProblem();
        }

        return Results.Ok(await checker.CheckAsync(target, context.RequestAborted).ConfigureAwait(false));
    }
}

/// <summary>The target of a deletion check, from the API's ids.</summary>
internal static class DeletionTargets
{
    public static DeletionTarget? Parse(string? kind, string? id, string? workspace, string? dataset)
    {
        if (!WorkspaceId.TryParse(workspace, out var owner))
        {
            return null;
        }

        DatasetId? datasetHint = DatasetId.TryParse(dataset, out var parsedDataset) ? parsedDataset : null;
        return kind?.ToUpperInvariant() switch
        {
            "DOCUMENT" when DocumentId.TryParse(id, out var document) => new DeletionTarget(DeletionTargetKind.Document, owner, document.ToString(), document.Value, datasetHint?.Value),
            "DATASET" when DatasetId.TryParse(id, out var deleted) => new DeletionTarget(DeletionTargetKind.Dataset, owner, deleted.ToString(), deleted.Value),
            "WORKSPACE" => new DeletionTarget(DeletionTargetKind.Workspace, owner, owner.ToString(), owner.Value),
            _ => null,
        };
    }
}
