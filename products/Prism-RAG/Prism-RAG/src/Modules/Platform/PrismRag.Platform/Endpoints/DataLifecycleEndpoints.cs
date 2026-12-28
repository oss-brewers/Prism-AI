using PrismRag.Abstractions.Operations;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Infrastructure.Api;
using PrismRag.Platform.Application;
using PrismRag.Platform.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Platform.Endpoints;

/// <summary>
/// An operator's routes of a tenant (design 09, section 3; L10; C3.5), under <c>admin/tenants/{tenant}</c>: its name and
/// state, its limits, its retention, its export and its erasure (C6.5). Each acts in the tenant the route names, in its scope,
/// whatever tenant the operator's own credential names; the deletion check stays under <c>admin</c>.
/// </summary>
internal sealed class DataLifecycleEndpointModule : IEndpointModule
{
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var tenants = endpoints.MapApiGroup("admin/tenants", "Administration").Protected();
        tenants.MapGet("/{tenant}", GetTenantAsync).WithName("GetTenant").Produces<TenantResponse>().RequirePlatformAdmin("A tenant's name and state.");
        tenants.MapPut("/{tenant}", UpdateTenantAsync).WithName("UpdateTenant").Produces<TenantResponse>()
            .RequirePlatformAdmin("Names, suspends or resumes a tenant.").Audited("tenant.change", "tenant", "tenant");
        tenants.MapPost("/{tenant}:erase", EraseTenantAsync).WithName("EraseTenant").Produces<OperationResponse>(StatusCodes.Status202Accepted)
            .RequirePlatformAdmin("Erases a tenant's data, as an operation whose result is what was removed, by store and by module.").Audited("tenant.erase", "tenant", "tenant");
        tenants.MapPut("/{tenant}/limits", ReplaceLimitsAsync).WithName("ReplaceTenantLimits").Produces<TenantQuotasResponse>()
            .RequirePlatformAdmin("Replaces a tenant's own limits; a kind left out takes the defaults.").Audited("limits.change", "tenant", "tenant");
        tenants.MapGet("/{tenant}/limits", LimitsAsync).WithName("GetTenantLimits").Produces<TenantQuotasResponse>().RequirePlatformAdmin("A tenant's limits and what it uses.");
        tenants.MapPut("/{tenant}/limits/{kind}", SetLimitAsync).WithName("SetTenantLimit").Produces<TenantQuotasResponse>()
            .RequirePlatformAdmin("Sets a limit of a tenant.").Audited("quota.change", "quota", "kind");
        tenants.MapGet("/{tenant}/retention", RetentionAsync).WithName("GetTenantRetention").Produces<IReadOnlyList<RetentionSettingResponse>>().RequirePlatformAdmin("A tenant's retention periods.");
        tenants.MapPut("/{tenant}/retention/{category}", SetRetentionAsync).WithName("SetTenantRetention").Produces<IReadOnlyList<RetentionSettingResponse>>()
            .RequirePlatformAdmin("Sets a retention period of a tenant.").Audited("retention.change", "retention", "category");
        tenants.MapPost("/{tenant}:export", StartExportAsync).WithName("ExportTenant").Produces<TenantExportResponse>(StatusCodes.Status202Accepted)
            .RequirePlatformAdmin("Exports a tenant's data.").Audited("tenant.export", "tenant", "tenant");
        tenants.MapGet("/{tenant}/exports", ListExportsAsync).WithName("ListTenantExports").Produces<IReadOnlyList<TenantExportResponse>>().RequirePlatformAdmin("A tenant's exports.");
        tenants.MapGet("/{tenant}/exports/{exportId:guid}", GetExportAsync).WithName("GetTenantExport").Produces<TenantExportResponse>().RequirePlatformAdmin("An export of a tenant.");
        tenants.MapGet("/{tenant}/exports/{exportId:guid}/download", DownloadExportAsync).WithName("DownloadTenantExport").Produces(StatusCodes.Status200OK, contentType: "application/zip")
            .RequirePlatformAdmin("Downloads an export of a tenant.").Audited("tenant.export_download", "tenant", "tenant");

        var admin = endpoints.MapApiGroup("admin", "Administration").Protected();
        admin.MapGet("/deletion-check", CheckDeletionAsync).WithName("CheckDeletion").Produces<DeletionReportResponse>().RequirePlatformAdmin("Checks that a deletion left no derived data behind.");
    }

    private static IResult Invalid(string tenant) => Error.NotFound(TenantErrorCodes.Invalid, $"There is no tenant {tenant}.").ToProblem();

    private static async Task<IResult> GetTenantAsync(string tenant, TenantAdministration tenants, HttpContext context) =>
        TenantId.TryParse(tenant, out var target) ? Results.Ok(await tenants.GetAsync(target, context.RequestAborted).ConfigureAwait(false)) : Invalid(tenant);

    private static async Task<IResult> UpdateTenantAsync(string tenant, UpdateTenantRequest request, TenantAdministration tenants, HttpContext context) =>
        TenantId.TryParse(tenant, out var target) ? (await tenants.UpdateAsync(target, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult() : Invalid(tenant);

    private static async Task<IResult> EraseTenantAsync(string tenant, TenantAdministration tenants, HttpContext context)
    {
        if (!TenantId.TryParse(tenant, out var target))
        {
            return Invalid(tenant);
        }

        var started = await tenants.EraseAsync(target, context.RequestAborted).ConfigureAwait(false);
        return started.IsFailure ? started.Error.ToProblem() : Results.Accepted($"/api/v1/operations/{started.Value.Id}", started.Value);
    }

    private static async Task<IResult> ReplaceLimitsAsync(string tenant, SetTenantLimitsRequest request, QuotaAdministration quotas, HttpContext context) =>
        TenantId.TryParse(tenant, out var target) ? (await quotas.ReplaceAsync(target, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult() : Invalid(tenant);

    private static async Task<IResult> LimitsAsync(string tenant, QuotaAdministration quotas, HttpContext context) =>
        TenantId.TryParse(tenant, out var target) ? Results.Ok(await quotas.GetAsync(target, context.RequestAborted).ConfigureAwait(false)) : Invalid(tenant);

    private static async Task<IResult> SetLimitAsync(string tenant, string kind, SetQuotaRequest request, QuotaAdministration quotas, HttpContext context)
    {
        if (!TenantId.TryParse(tenant, out var target))
        {
            return Invalid(tenant);
        }

        if (!QuotaKinds.TryParse(kind, out var parsed))
        {
            return Error.NotFound(QuotaErrorCodes.UnknownKind, $"No limit is named {kind}.").ToProblem();
        }

        return (await quotas.SetAsync(target, parsed, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();
    }

    private static async Task<IResult> RetentionAsync(string tenant, OperatorScope crossing, WorkspaceRetention retention, HttpContext context)
    {
        if (!TenantId.TryParse(tenant, out var target))
        {
            return Invalid(tenant);
        }

        using (crossing.Enter(target))
        {
            return Results.Ok(await retention.ListAsync(target, context.RequestAborted).ConfigureAwait(false));
        }
    }

    private static async Task<IResult> SetRetentionAsync(string tenant, string category, SetRetentionRequest request, OperatorScope crossing, WorkspaceRetention retention, HttpContext context)
    {
        if (!TenantId.TryParse(tenant, out var target))
        {
            return Invalid(tenant);
        }

        if (!RetentionPolicy.TryParse(category, out var parsed))
        {
            return Error.NotFound(DataLifecycleErrorCodes.UnknownCategory, $"No retention category is named {category}.").ToProblem();
        }

        using (crossing.Enter(target))
        {
            var set = await retention.SetAsync(target, parsed, request.Value, context.RequestAborted).ConfigureAwait(false);
            return set.IsFailure ? set.Error.ToProblem() : Results.Ok(await retention.ListAsync(target, context.RequestAborted).ConfigureAwait(false));
        }
    }

    private static async Task<IResult> StartExportAsync(string tenant, OperatorScope crossing, TenantExportService exports, HttpContext context)
    {
        if (!TenantId.TryParse(tenant, out var target))
        {
            return Invalid(tenant);
        }

        using (crossing.Enter(target))
        {
            var started = await exports.StartAsync(target, context.RequestAborted).ConfigureAwait(false);
            return Results.Accepted($"/api/v1/admin/tenants/{target}/exports/{started.OperationId}", started);
        }
    }

    private static async Task<IResult> ListExportsAsync(string tenant, OperatorScope crossing, TenantExportService exports, HttpContext context)
    {
        if (!TenantId.TryParse(tenant, out var target))
        {
            return Invalid(tenant);
        }

        using (crossing.Enter(target))
        {
            return Results.Ok(await exports.ListAsync(target, context.RequestAborted).ConfigureAwait(false));
        }
    }

    private static async Task<IResult> GetExportAsync(string tenant, Guid exportId, OperatorScope crossing, TenantExportService exports, HttpContext context)
    {
        if (!TenantId.TryParse(tenant, out var target))
        {
            return Invalid(tenant);
        }

        using (crossing.Enter(target))
        {
            return (await exports.GetAsync(target, exportId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();
        }
    }

    private static async Task<IResult> DownloadExportAsync(string tenant, Guid exportId, OperatorScope crossing, TenantExportService exports, HttpContext context)
    {
        if (!TenantId.TryParse(tenant, out var target))
        {
            return Invalid(tenant);
        }

        using (crossing.Enter(target))
        {
            var opened = await exports.OpenAsync(target, exportId, context.RequestAborted).ConfigureAwait(false);
            return opened.IsFailure ? opened.Error.ToProblem() : Results.File(opened.Value.Content, "application/zip", opened.Value.FileName);
        }
    }

    private static async Task<IResult> CheckDeletionAsync(string kind, string id, string tenant, string? dataset, DeletionCompletenessChecker checker, HttpContext context)
    {
        if (DeletionTargets.Parse(kind, id, tenant, dataset) is not { } target)
        {
            return new ValidationError([new("kind", "Name a kind (document, dataset or tenant), the id of what was deleted and its tenant; a document may name its dataset.")], DataLifecycleErrorCodes.InvalidTarget).ToProblem();
        }

        return Results.Ok(await checker.CheckAsync(target, context.RequestAborted).ConfigureAwait(false));
    }
}

/// <summary>The target of a deletion check, from the API's ids.</summary>
internal static class DeletionTargets
{
    public static DeletionTarget? Parse(string? kind, string? id, string? tenant, string? dataset)
    {
        if (!TenantId.TryParse(tenant, out var owner))
        {
            return null;
        }

        DatasetId? datasetHint = DatasetId.TryParse(dataset, out var parsedDataset) ? parsedDataset : null;
        return kind?.ToUpperInvariant() switch
        {
            "DOCUMENT" when DocumentId.TryParse(id, out var document) => new DeletionTarget(DeletionTargetKind.Document, owner, document.ToString(), document.Value, datasetHint?.Value),
            "DATASET" when DatasetId.TryParse(id, out var deleted) => new DeletionTarget(DeletionTargetKind.Dataset, owner, deleted.ToString(), deleted.Value),
            "TENANT" or "WORKSPACE" => new DeletionTarget(DeletionTargetKind.Tenant, owner, owner.ToString(), Guid.Empty),
            _ => null,
        };
    }
}
