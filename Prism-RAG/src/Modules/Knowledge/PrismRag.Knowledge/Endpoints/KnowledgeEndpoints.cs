using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Knowledge.Application;
using PrismRag.Knowledge.Contracts;
using PrismRag.Knowledge.Infrastructure;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PageRequest = PrismRag.Infrastructure.Api.PageRequest;

namespace PrismRag.Knowledge.Endpoints;

/// <summary>
/// The Knowledge module's routes: datasets (FR-DS-001…009) in the workspace the request acts in. Every member lists and
/// reads the datasets they can see; editors and above create; a dataset's settings are changed by its owner, or by
/// editors and above when it is shared; it is deleted, or its sharing changed, by its owner or the workspace's owners and
/// admins. A change carries the <c>If-Match</c> of the version it was made from.
/// </summary>
internal sealed class KnowledgeEndpointModule : IEndpointModule
{
    /// <summary>The scope a key needs to read datasets.</summary>
    public const string ReadScope = "datasets:read";

    /// <summary>The scope a key needs to change them.</summary>
    public const string WriteScope = "datasets:write";

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var datasets = endpoints.MapApiGroup("datasets", "Knowledge").Protected();
        datasets.MapGet("/", ListAsync).WithName("ListDatasets").Produces<Page<DatasetDto>>().RequirePermission(Permission.Read, ReadScope);
        datasets.MapPost("/", CreateAsync).WithName("CreateDataset").Produces<DatasetDto>(StatusCodes.Status201Created).RequirePermission(Permission.Create, WriteScope);
        datasets.MapGet("/{datasetId}", GetAsync).WithName("GetDataset").Produces<DatasetDto>().RequirePermission(Permission.Read, ReadScope, DatasetRefResolver.Kind);
        // The permission comes before the entity tag, so that a caller who may not see the dataset learns nothing of it.
        datasets.MapPatch("/{datasetId}", UpdateAsync).WithName("UpdateDataset").Produces<DatasetDto>()
            .RequirePermission(Permission.Edit, WriteScope, DatasetRefResolver.Kind).RequireIfMatch().Audited("dataset.update", "dataset", DatasetRefResolver.RouteValue);
        datasets.MapDelete("/{datasetId}", DeleteAsync).WithName("DeleteDataset").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Delete, WriteScope, DatasetRefResolver.Kind).Audited("dataset.delete", "dataset", DatasetRefResolver.RouteValue);
        datasets.MapGet("/{datasetId}/stats", StatsAsync).WithName("GetDatasetStats").Produces<DatasetStats>().RequirePermission(Permission.Read, ReadScope, DatasetRefResolver.Kind);
    }

    // The permission filter has resolved the workspace, and the dataset where the route names one, before a handler runs.
    private static WorkspaceId Workspace(IWorkspaceContext workspace) => workspace.Current.GetValueOrDefault();

    private static DatasetId Dataset(string datasetId) => DatasetId.Parse(datasetId);

    private static IResult Versioned(Result<VersionedDataset> result, HttpContext context, int status = StatusCodes.Status200OK)
    {
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        EntityTags.Set(context.Response, result.Value.Version);
        return status == StatusCodes.Status201Created
            ? Results.Created(new Uri($"/api/v1/datasets/{result.Value.Dataset.Id}", UriKind.Relative), result.Value.Dataset)
            : Results.Ok(result.Value.Dataset);
    }

    private static async Task<IResult> ListAsync(PageRequest page, string? search, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new ListDatasetsQuery(Workspace(workspace), search, page), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> CreateAsync(CreateDatasetRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        Versioned(await dispatcher.SendAsync(new CreateDatasetCommand(Workspace(workspace), request), context.RequestAborted).ConfigureAwait(false), context, StatusCodes.Status201Created);

    private static async Task<IResult> GetAsync(string datasetId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        Versioned(await dispatcher.QueryAsync(new GetDatasetQuery(Workspace(workspace), Dataset(datasetId)), context.RequestAborted).ConfigureAwait(false), context);

    private static async Task<IResult> UpdateAsync(string datasetId, UpdateDatasetRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        // The If-Match filter has checked that the header names a tag.
        var ifMatch = EntityTags.IfMatch(context.Request).GetValueOrDefault();
        return Versioned(await dispatcher.SendAsync(new UpdateDatasetCommand(Workspace(workspace), Dataset(datasetId), request, ifMatch), context.RequestAborted).ConfigureAwait(false), context);
    }

    private static async Task<IResult> DeleteAsync(string datasetId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new DeleteDatasetCommand(Workspace(workspace), Dataset(datasetId)), context.RequestAborted).ConfigureAwait(false);
        return result.Match(_ => Results.NoContent(), error => error.ToProblem());
    }

    private static async Task<IResult> StatsAsync(string datasetId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new GetDatasetStatsQuery(Workspace(workspace), Dataset(datasetId)), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();
}
