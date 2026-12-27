using PrismRag.Abstractions.Access;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Infrastructure.Api;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Contracts;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;
using PageRequest = PrismRag.Infrastructure.Api.PageRequest;

namespace PrismRag.Ingestion.Endpoints;

/// <summary>
/// The Ingestion module's routes: starting, cancelling and retrying the parsing of a dataset's documents (FR-ING-003, 004,
/// 006), which is editing the dataset; the dataset's ingestion log and the workspace's task list (FR-DS-014, FR-ING-011);
/// and the dataset's progress stream (FR-ING-010), as server-sent events that resume after the last one a client saw.
/// </summary>
internal sealed class IngestionEndpointModule : IEndpointModule
{
    /// <summary>The scope a key needs to read the log.</summary>
    public const string ReadScope = "datasets:read";

    /// <summary>The scope a key needs to start or stop runs.</summary>
    public const string WriteScope = "datasets:write";

    /// <summary>How often a quiet progress stream says it is still there.</summary>
    public static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(15);

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var datasets = endpoints.MapApiGroup("datasets", "Ingestion").Protected();
        datasets.MapPost("/{datasetId}/documents:parse", ParseAsync).WithName("ParseDocuments").Produces<IReadOnlyList<IngestionRunDto>>(StatusCodes.Status202Accepted)
            .RequirePermission(Permission.Edit, WriteScope, KnowledgeResources.Dataset);
        datasets.MapPost("/{datasetId}/documents:reapply", ReapplyAsync).WithName("ReapplyDocuments").WithSummary("Ingests again the documents whose configuration changed since their last run; with dryRun, only counts them.")
            .Produces<ReapplyResponse>().RequirePermission(Permission.Edit, WriteScope, KnowledgeResources.Dataset).Audited("document.reapply", KnowledgeResources.Dataset, "datasetId");
        datasets.MapPost("/{datasetId}/documents:cancel", CancelAsync).WithName("CancelDocumentIngestion").Produces<IngestionCancelResponse>()
            .RequirePermission(Permission.Edit, WriteScope, KnowledgeResources.Dataset);
        datasets.MapPost("/{datasetId}/documents:retry", RetryAsync).WithName("RetryDocumentIngestion").Produces<IReadOnlyList<IngestionRunDto>>(StatusCodes.Status202Accepted)
            .RequirePermission(Permission.Edit, WriteScope, KnowledgeResources.Dataset);
        datasets.MapGet("/{datasetId}/ingestion-runs", ListDatasetRunsAsync).WithName("ListDatasetIngestionRuns").Produces<Page<IngestionRunDto>>()
            .RequirePermission(Permission.Read, ReadScope, KnowledgeResources.Dataset);
        datasets.MapGet("/{datasetId}/events", StreamAsync).WithName("StreamDatasetProgress").Produces(StatusCodes.Status200OK, contentType: "text/event-stream")
            .RequirePermission(Permission.Read, ReadScope, KnowledgeResources.Dataset);

        datasets.MapPost("/{datasetId}/reembed", ReembedAsync).WithName("ReembedDataset").Produces<SearchOperationAccepted>(StatusCodes.Status202Accepted)
            .RequirePermission(Permission.Edit, WriteScope, KnowledgeResources.Dataset);

        // The search store's maintenance (design document 03, section 13.1), the platform's: a store holds every workspace.
        var search = endpoints.MapApiGroup("admin/search", "Administration").Protected();
        search.MapPost("/migrate", MigrateAsync).WithName("MigrateSearchIndex").Produces<SearchOperationAccepted>(StatusCodes.Status202Accepted)
            .RequirePlatformAdmin("Copies every record of the search store into another.").Audited("search.migrate");
        search.MapPost("/verify", VerifyAsync).WithName("VerifySearchIndex").Produces<SearchOperationAccepted>(StatusCodes.Status202Accepted)
            .RequirePlatformAdmin("Compares the search store with another.");
        search.MapPost("/rebuild", RebuildAsync).WithName("RebuildSearchIndex").Produces<SearchOperationAccepted>(StatusCodes.Status202Accepted)
            .RequirePlatformAdmin("Builds the search index again from the stage results and the embedding cache.").Audited("search.rebuild");

        // The blob store's migration into another (WP-9.6), the platform's too: a store holds every workspace's files.
        var storage = endpoints.MapApiGroup("admin/storage", "Administration").Protected();
        storage.MapPost("/migrate", MigrateStorageAsync).WithName("MigrateBlobStore").Produces<SearchOperationAccepted>(StatusCodes.Status202Accepted)
            .RequirePlatformAdmin("Copies every blob of the blob store into another, each verified by its hash.").Audited("storage.migrate");

        var runs = endpoints.MapApiGroup("ingestion-runs", "Ingestion").Protected();
        runs.MapGet("/", ListWorkspaceRunsAsync).WithName("ListIngestionRuns").Produces<Page<IngestionRunDto>>().RequirePermission(Permission.Read, ReadScope);
        runs.MapGet("/{runId}", GetRunAsync).WithName("GetIngestionRun").Produces<IngestionRunDetailDto>().RequirePermission(Permission.Read, ReadScope);
    }

    private static DatasetId Dataset(string datasetId) => DatasetId.TryParse(datasetId, out var id) ? id : default;

    private static async Task<IResult> ParseAsync(string datasetId, IngestionDocumentsRequest request, IIngestionService ingestion, HttpContext context) =>
        (await ingestion.StartAsync(Dataset(datasetId), request, IngestionTriggers.Manual, context.RequestAborted).ConfigureAwait(false))
            .Match(started => Results.Accepted(value: started), error => error.ToProblem());

    private static async Task<IResult> ReapplyAsync(string datasetId, ReapplyRequest request, IIngestionService ingestion, HttpContext context) =>
        (await ingestion.ReapplyAsync(Dataset(datasetId), request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> CancelAsync(string datasetId, IngestionDocumentsRequest request, IIngestionService ingestion, HttpContext context) =>
        (await ingestion.CancelAsync(Dataset(datasetId), request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> RetryAsync(string datasetId, IngestionDocumentsRequest request, IIngestionService ingestion, HttpContext context) =>
        (await ingestion.RetryAsync(Dataset(datasetId), request, context.RequestAborted).ConfigureAwait(false))
            .Match(retried => Results.Accepted(value: retried), error => error.ToProblem());

    private static async Task<IResult> ReembedAsync(string datasetId, ReembedRequest request, Maintenance.SearchMaintenanceStarter starter, HttpContext context) =>
        Accepted(await starter.ReembedAsync(Dataset(datasetId), request, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> MigrateAsync(SearchMigrationRequest request, Maintenance.SearchMaintenanceStarter starter, HttpContext context) =>
        Accepted(await starter.MigrateAsync(request, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> MigrateStorageAsync(StorageMigrationRequest request, Maintenance.SearchMaintenanceStarter starter, HttpContext context) =>
        Accepted(await starter.MigrateStorageAsync(request, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> VerifyAsync(SearchVerificationRequest request, Maintenance.SearchMaintenanceStarter starter, HttpContext context) =>
        Accepted(await starter.VerifyAsync(request, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> RebuildAsync(SearchRebuildRequest request, Maintenance.SearchMaintenanceStarter starter, HttpContext context) =>
        Accepted(await starter.RebuildAsync(request, context.RequestAborted).ConfigureAwait(false));

    private static IResult Accepted(PrismRag.SharedKernel.Result<SearchOperationAccepted> result) =>
        result.Match(started => Results.Accepted($"/api/v1/operations/{started.OperationId}", started), error => error.ToProblem());

    private static async Task<IResult> ListDatasetRunsAsync(string datasetId, PageRequest page, string? status, DateTimeOffset? from, DateTimeOffset? to, IngestionQueries queries, HttpContext context) =>
        (await queries.ListAsync(Dataset(datasetId), status, from, to, activeOnly: false, page, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> ListWorkspaceRunsAsync(PageRequest page, string? status, IngestionQueries queries, HttpContext context) =>
        (await queries.ListAsync(null, status, null, null, activeOnly: true, page, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    // The id is read here, so that the route's permission is decided before anything is said of the id.
    private static async Task<IResult> GetRunAsync(string runId, IngestionQueries queries, HttpContext context) =>
        (await queries.GetAsync(Guid.TryParse(runId, out var id) ? id : Guid.Empty, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    // The runs of the dataset that changed after the client's last event, then each change as it happens.
    private static async Task<IResult> StreamAsync(string datasetId, IngestionQueries queries, IngestionProgressHub hub, IKnowledgeContext workspace, HttpContext context)
    {
        var dataset = Dataset(datasetId);
        var aborted = context.RequestAborted;
        var after = long.TryParse(context.Request.Headers["Last-Event-ID"].ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var last) ? last : 0;
        var response = context.Response;
        response.Headers.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no";

        // Listening before reading what changed, so that no change falls between the two.
        using var listener = hub.Listen(workspace.Current.GetValueOrDefault(), dataset);
        foreach (var run in await queries.ChangedSinceAsync(dataset, after, aborted).ConfigureAwait(false))
        {
            await WriteAsync(response, run, aborted).ConfigureAwait(false);
            after = run.Version;
        }

        await response.Body.FlushAsync(aborted).ConfigureAwait(false);
        Task<IngestionRunDto>? reading = null;
        try
        {
            while (!aborted.IsCancellationRequested)
            {
                reading ??= listener.Reader.ReadAsync(aborted).AsTask();
                var quiet = Task.Delay(KeepAlive, aborted);
                if (await Task.WhenAny(reading, quiet).ConfigureAwait(false) != reading)
                {
                    await response.WriteAsync(": keep-alive\n\n", aborted).ConfigureAwait(false);
                    await response.Body.FlushAsync(aborted).ConfigureAwait(false);
                    continue;
                }

                var changed = await reading.ConfigureAwait(false);
                reading = null;
                if (changed.Version > after)
                {
                    await WriteAsync(response, changed, aborted).ConfigureAwait(false);
                    after = changed.Version;
                }
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or System.Threading.Channels.ChannelClosedException)
        {
            // The client went away.
        }

        return Results.Empty;
    }

    private static async Task WriteAsync(HttpResponse response, IngestionRunDto run, CancellationToken cancellationToken)
    {
        var data = JsonSerializer.Serialize(run, JsonSerializerOptions.Web);
        await response.WriteAsync($"id: {run.Version.ToString(CultureInfo.InvariantCulture)}\nevent: progress\ndata: {data}\n\n", cancellationToken).ConfigureAwait(false);
        await response.Body.FlushAsync(cancellationToken).ConfigureAwait(false);
    }
}
