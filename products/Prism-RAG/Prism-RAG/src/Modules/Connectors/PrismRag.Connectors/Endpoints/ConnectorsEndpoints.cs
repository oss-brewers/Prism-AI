using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Abstractions.Access;
using PrismRag.Connectors.Application;
using PrismRag.Connectors.Contracts;
using PrismRag.Connectors.Domain;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Connectors.Endpoints;

/// <summary>
/// The Connectors module's routes (FR-CON-001…004): the connector catalogue, which every member reads; the workspace's
/// data sources, their tests, OAuth sign-in and links to datasets, with the syncs a link asks for and its runs, which the
/// workspace's owners and admins manage; and the OAuth callback, which the source's consent page sends the browser to.
/// </summary>
internal sealed class ConnectorsEndpointModule : IEndpointModule
{
    private const string Callback = "The source's consent page sends the browser here; the flow's random state, which only the admin who started it was given, names the data source.";

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapApiGroup("connectors", "Connectors").Protected()
            .MapGet("/", (ConnectorCatalog catalog) => Results.Ok(catalog.List()))
            .WithName("ListConnectors").Produces<IReadOnlyList<ConnectorDto>>().RequirePermission(Permission.Read);

        var sources = endpoints.MapApiGroup("data-sources", "Connectors").Protected();
        sources.MapGet("/", async (DataSources dataSources, HttpContext context) => Results.Ok(await dataSources.ListAsync(context.RequestAborted).ConfigureAwait(false)))
            .WithName("ListDataSources").Produces<IReadOnlyList<DataSourceDto>>().RequirePermission(Permission.ManageIntegrations);
        sources.MapPost("/", async (DataSourceRequest request, DataSources dataSources, HttpContext context) =>
                (await dataSources.CreateAsync(request, context.RequestAborted).ConfigureAwait(false))
                    .Match(source => Results.Created(new Uri($"/rag/v1/data-sources/{source.Id}", UriKind.Relative), source), error => error.ToProblem()))
            .WithName("CreateDataSource").Produces<DataSourceDto>(StatusCodes.Status201Created)
            .RequirePermission(Permission.ManageIntegrations).Audited("data_source.create", "data_source");
        endpoints.MapApiGroup("data-sources:test", "Connectors").Protected().MapPost("/", async (DataSourceRequest request, DataSources dataSources, HttpContext context) =>
                (await dataSources.TestAsync(request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("TestNewDataSource").Produces<DataSourceTestResponse>().RequirePermission(Permission.ManageIntegrations);
        sources.MapGet("/{dataSourceId:guid}", async (Guid dataSourceId, DataSources dataSources, HttpContext context) =>
                (await dataSources.GetAsync(dataSourceId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("GetDataSource").Produces<DataSourceDto>().RequirePermission(Permission.ManageIntegrations);
        sources.MapPut("/{dataSourceId:guid}", async (Guid dataSourceId, DataSourceRequest request, DataSources dataSources, HttpContext context) =>
                (await dataSources.UpdateAsync(dataSourceId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("UpdateDataSource").Produces<DataSourceDto>()
            .RequirePermission(Permission.ManageIntegrations).Audited("data_source.update", "data_source");
        sources.MapDelete("/{dataSourceId:guid}", async (Guid dataSourceId, DataSources dataSources, HttpContext context) =>
                NoContent(await dataSources.DeleteAsync(dataSourceId, context.RequestAborted).ConfigureAwait(false)))
            .WithName("DeleteDataSource").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.ManageIntegrations).Audited("data_source.delete", "data_source");
        sources.MapPost("/{dataSourceId:guid}:test", async (Guid dataSourceId, DataSources dataSources, HttpContext context) =>
                (await dataSources.TestAsync(dataSourceId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("TestDataSource").Produces<DataSourceTestResponse>().RequirePermission(Permission.ManageIntegrations);
        sources.MapPost("/{dataSourceId:guid}:pause", async (Guid dataSourceId, DataSources dataSources, HttpContext context) =>
                (await dataSources.PauseAsync(dataSourceId, paused: true, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("PauseDataSource").Produces<DataSourceDto>().RequirePermission(Permission.ManageIntegrations);
        sources.MapPost("/{dataSourceId:guid}:resume", async (Guid dataSourceId, DataSources dataSources, HttpContext context) =>
                (await dataSources.PauseAsync(dataSourceId, paused: false, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("ResumeDataSource").Produces<DataSourceDto>().RequirePermission(Permission.ManageIntegrations);
        sources.MapPost("/{dataSourceId:guid}/oauth/start", async (Guid dataSourceId, OAuthStartRequest? request, OAuthFlowService oauth, HttpContext context) =>
                (await oauth.StartAsync(dataSourceId, BaseOf(context.Request), request?.ReturnUrl, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("StartDataSourceOAuth").Produces<OAuthStartResponse>()
            .RequirePermission(Permission.ManageIntegrations).Audited("data_source.oauth_start", "data_source");

        sources.MapGet("/{dataSourceId:guid}/links", async (Guid dataSourceId, DataSources dataSources, HttpContext context) =>
                (await dataSources.LinksAsync(dataSourceId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("ListDataSourceLinks").Produces<IReadOnlyList<LinkDto>>().RequirePermission(Permission.ManageIntegrations);
        sources.MapPost("/{dataSourceId:guid}/links", async (Guid dataSourceId, LinkRequest request, DataSources dataSources, HttpContext context) =>
                (await dataSources.CreateLinkAsync(dataSourceId, request, context.RequestAborted).ConfigureAwait(false))
                    .Match(link => Results.Created(new Uri($"/rag/v1/data-sources/{dataSourceId}/links/{link.Id}", UriKind.Relative), link), error => error.ToProblem()))
            .WithName("CreateDataSourceLink").Produces<LinkDto>(StatusCodes.Status201Created)
            .RequirePermission(Permission.ManageIntegrations).Audited("data_source.link_create", "data_source");
        sources.MapPut("/{dataSourceId:guid}/links/{linkId:guid}", async (Guid dataSourceId, Guid linkId, LinkRequest request, DataSources dataSources, HttpContext context) =>
                (await dataSources.UpdateLinkAsync(dataSourceId, linkId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("UpdateDataSourceLink").Produces<LinkDto>()
            .RequirePermission(Permission.ManageIntegrations).Audited("data_source.link_update", "data_source");
        sources.MapDelete("/{dataSourceId:guid}/links/{linkId:guid}", async (Guid dataSourceId, Guid linkId, DataSources dataSources, HttpContext context) =>
                NoContent(await dataSources.DeleteLinkAsync(dataSourceId, linkId, context.RequestAborted).ConfigureAwait(false)))
            .WithName("DeleteDataSourceLink").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.ManageIntegrations).Audited("data_source.link_delete", "data_source");
        foreach (var (action, kind) in new[] { ("sync", SyncRunKinds.Sync), ("resume", SyncRunKinds.Sync), ("rebuild", SyncRunKinds.Rebuild), ("sync-permissions", SyncRunKinds.Permissions) })
        {
            sources.MapPost($"/{{dataSourceId:guid}}/links/{{linkId:guid}}:{action}", async (Guid dataSourceId, Guid linkId, DataSources dataSources, HttpContext context) =>
                    (await dataSources.RequestAsync(dataSourceId, linkId, kind, context.RequestAborted).ConfigureAwait(false))
                        .Match(requested => Results.Accepted(value: requested), error => error.ToProblem()))
                .WithName($"{string.Concat(action.Split('-').Select(part => char.ToUpperInvariant(part[0]) + part[1..]))}DataSourceLink").Produces<SyncRequestedResponse>(StatusCodes.Status202Accepted)
                .RequirePermission(Permission.ManageIntegrations).Audited($"data_source.link_{action.Replace('-', '_')}", "data_source");
        }

        foreach (var (action, confirmed) in new[] { ("prune", false), ("confirm-prune", true) })
        {
            sources.MapPost($"/{{dataSourceId:guid}}/links/{{linkId:guid}}:{action}", async (Guid dataSourceId, Guid linkId, DataSources dataSources, HttpContext context) =>
                    (await dataSources.PruneAsync(dataSourceId, linkId, confirmed, context.RequestAborted).ConfigureAwait(false))
                        .Match(requested => Results.Accepted(value: requested), error => error.ToProblem()))
                .WithName(confirmed ? "ConfirmDataSourceLinkPrune" : "PruneDataSourceLink").Produces<SyncRequestedResponse>(StatusCodes.Status202Accepted)
                .RequirePermission(Permission.ManageIntegrations).Audited($"data_source.link_{action.Replace('-', '_')}", "data_source");
        }

        sources.MapGet("/{dataSourceId:guid}/links/{linkId:guid}/runs", async (Guid dataSourceId, Guid linkId, SyncLogQueries log, HttpContext context) =>
                (await log.ForLinkAsync(dataSourceId, linkId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("ListDataSourceLinkRuns").Produces<IReadOnlyList<SyncRunDto>>().RequirePermission(Permission.ManageIntegrations);
        sources.MapGet("/{dataSourceId:guid}/runs", async (Guid dataSourceId, SyncLogQueries log, HttpContext context) =>
                (await log.ForDataSourceAsync(dataSourceId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("ListDataSourceRuns").Produces<IReadOnlyList<SyncRunDto>>().RequirePermission(Permission.ManageIntegrations);

        // The links of a dataset, from the dataset's side (FR-DS-015).
        var datasets = endpoints.MapApiGroup("datasets", "Connectors").Protected();
        datasets.MapGet("/{datasetId}/data-sources", async (string datasetId, DataSources dataSources, HttpContext context) =>
                DatasetId.TryParse(datasetId, out var dataset) ? (await dataSources.LinksOfDatasetAsync(dataset, context.RequestAborted).ConfigureAwait(false)).ToHttpResult() : DataSources.NotFoundDataset.ToProblem())
            .WithName("ListDatasetDataSources").Produces<IReadOnlyList<LinkDto>>().RequirePermission(Permission.ManageIntegrations);
        datasets.MapPost("/{datasetId}/data-sources", async (string datasetId, DatasetLinkRequest request, DataSources dataSources, HttpContext context) =>
                !DatasetId.TryParse(datasetId, out var dataset) ? DataSources.NotFoundDataset.ToProblem()
                : (await dataSources.CreateLinkAsync(request.DataSource, request.For(dataset), context.RequestAborted).ConfigureAwait(false))
                    .Match(link => Results.Created(new Uri($"/rag/v1/data-sources/{request.DataSource}/links/{link.Id}", UriKind.Relative), link), error => error.ToProblem()))
            .WithName("CreateDatasetDataSourceLink").Produces<LinkDto>(StatusCodes.Status201Created)
            .RequirePermission(Permission.ManageIntegrations).Audited("data_source.link_create", "data_source");

        endpoints.MapApiGroup("oauth", "Connectors")
            .MapGet("/callback/{connector}", async (string connector, string? code, string? state, string? error, OAuthFlowService oauth, HttpContext context) =>
                (await oauth.CallbackAsync(connector, code, state, error, context.RequestAborted).ConfigureAwait(false))
                    .Match(back => Results.Redirect(back.ToString()), failure => failure.ToProblem()))
            .WithName("CompleteDataSourceOAuth").Produces(StatusCodes.Status302Found).AllowAnonymousBecause(Callback);
    }

    // The address the API is reached at, which the source sends the browser back to.
    private static Uri BaseOf(HttpRequest request) => new($"{request.Scheme}://{request.Host}{request.PathBase}/");

    private static IResult NoContent(Result result) => result.IsSuccess ? Results.NoContent() : result.Error.ToProblem();
}
