using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Abstractions.Access;
using PrismRag.Infrastructure.Api;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Evaluation;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Endpoints;

/// <summary>
/// The routes of retrieval testing (FR-RET-021, FR-RET-022): a dataset's evaluation sets, their runs and history, two
/// runs compared, saved test queries, and one question compared under two settings. Whoever reads the dataset reads its
/// sets and runs; whoever edits it changes them and runs them, as a run is kept.
/// </summary>
internal sealed class EvaluationEndpointModule : IEndpointModule
{
    /// <summary>The scope a key needs to read evaluation sets and compare settings.</summary>
    public const string ReadScope = "datasets:read";

    /// <summary>The scope a key needs to change or run them.</summary>
    public const string WriteScope = "datasets:write";

    private const string Dataset = KnowledgeResources.Dataset;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var datasets = endpoints.MapApiGroup("datasets", "Retrieval").Protected();
        datasets.MapGet("/{datasetId}/evaluation-sets", async (string datasetId, EvaluationSets sets, HttpContext context) =>
                Results.Ok(await sets.ListAsync(DatasetId.Parse(datasetId), context.RequestAborted).ConfigureAwait(false)))
            .WithName("ListEvaluationSets").Produces<IReadOnlyList<EvaluationSetDto>>().RequirePermission(Permission.Read, ReadScope, Dataset);
        datasets.MapPost("/{datasetId}/evaluation-sets", async (string datasetId, EvaluationSetRequest request, EvaluationSets sets, HttpContext context) =>
                (await sets.CreateAsync(DatasetId.Parse(datasetId), request, context.RequestAborted).ConfigureAwait(false))
                    .Match(set => Results.Created(new Uri($"/rag/v1/datasets/{datasetId}/evaluation-sets/{set.Id}", UriKind.Relative), set), error => error.ToProblem()))
            .WithName("CreateEvaluationSet").Produces<EvaluationSetDto>(StatusCodes.Status201Created)
            .RequirePermission(Permission.Edit, WriteScope, Dataset).Audited("retrieval.evaluation_set_create", Dataset, KnowledgeResources.DatasetRouteValue);
        datasets.MapGet("/{datasetId}/evaluation-sets/{setId:guid}", async (string datasetId, Guid setId, EvaluationSets sets, HttpContext context) =>
                (await sets.GetAsync(DatasetId.Parse(datasetId), setId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("GetEvaluationSet").Produces<EvaluationSetDto>().RequirePermission(Permission.Read, ReadScope, Dataset);
        datasets.MapPut("/{datasetId}/evaluation-sets/{setId:guid}", async (string datasetId, Guid setId, EvaluationSetRequest request, EvaluationSets sets, HttpContext context) =>
                (await sets.ReplaceAsync(DatasetId.Parse(datasetId), setId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("ReplaceEvaluationSet").Produces<EvaluationSetDto>()
            .RequirePermission(Permission.Edit, WriteScope, Dataset).Audited("retrieval.evaluation_set_update", Dataset, KnowledgeResources.DatasetRouteValue);
        datasets.MapDelete("/{datasetId}/evaluation-sets/{setId:guid}", async (string datasetId, Guid setId, EvaluationSets sets, HttpContext context) =>
                NoContent(await sets.DeleteAsync(DatasetId.Parse(datasetId), setId, context.RequestAborted).ConfigureAwait(false)))
            .WithName("DeleteEvaluationSet").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Edit, WriteScope, Dataset).Audited("retrieval.evaluation_set_delete", Dataset, KnowledgeResources.DatasetRouteValue);

        datasets.MapPost("/{datasetId}/evaluation-sets/{setId:guid}/runs", async (string datasetId, Guid setId, EvaluationRunRequest request, EvaluationSets sets, HttpContext context) =>
                (await sets.RunAsync(DatasetId.Parse(datasetId), setId, request, context.RequestAborted).ConfigureAwait(false))
                    .Match(run => Results.Created(new Uri($"/rag/v1/datasets/{datasetId}/evaluation-sets/{setId}/runs/{run.Id}", UriKind.Relative), run), error => error.ToProblem()))
            .WithName("RunEvaluationSet").Produces<EvaluationRunDto>(StatusCodes.Status201Created).RequirePermission(Permission.Edit, WriteScope, Dataset);
        datasets.MapGet("/{datasetId}/evaluation-sets/{setId:guid}/runs", async (string datasetId, Guid setId, EvaluationSets sets, HttpContext context) =>
                (await sets.HistoryAsync(DatasetId.Parse(datasetId), setId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("ListEvaluationRuns").Produces<IReadOnlyList<EvaluationRunDto>>().RequirePermission(Permission.Read, ReadScope, Dataset);
        datasets.MapGet("/{datasetId}/evaluation-sets/{setId:guid}/runs/{runId:guid}", async (string datasetId, Guid setId, Guid runId, EvaluationSets sets, HttpContext context) =>
                (await sets.GetRunAsync(DatasetId.Parse(datasetId), setId, runId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("GetEvaluationRun").Produces<EvaluationRunDto>().RequirePermission(Permission.Read, ReadScope, Dataset);
        datasets.MapGet("/{datasetId}/evaluation-sets/{setId:guid}/comparison", async (string datasetId, Guid setId, Guid first, Guid other, EvaluationSets sets, HttpContext context) =>
                (await sets.CompareAsync(DatasetId.Parse(datasetId), setId, first, other, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("CompareEvaluationRuns").Produces<EvaluationComparisonDto>().RequirePermission(Permission.Read, ReadScope, Dataset);

        datasets.MapGet("/{datasetId}/saved-queries", async (string datasetId, EvaluationSets sets, HttpContext context) =>
                Results.Ok(await sets.SavedQueriesAsync(DatasetId.Parse(datasetId), context.RequestAborted).ConfigureAwait(false)))
            .WithName("ListSavedQueries").Produces<IReadOnlyList<SavedQueryDto>>().RequirePermission(Permission.Read, ReadScope, Dataset);
        datasets.MapPost("/{datasetId}/saved-queries", async (string datasetId, SavedQueryRequest request, EvaluationSets sets, HttpContext context) =>
                (await sets.SaveQueryAsync(DatasetId.Parse(datasetId), request, context.RequestAborted).ConfigureAwait(false))
                    .Match(query => Results.Created(new Uri($"/rag/v1/datasets/{datasetId}/saved-queries/{query.Id}", UriKind.Relative), query), error => error.ToProblem()))
            .WithName("SaveQuery").Produces<SavedQueryDto>(StatusCodes.Status201Created).RequirePermission(Permission.Edit, WriteScope, Dataset);
        datasets.MapDelete("/{datasetId}/saved-queries/{queryId:guid}", async (string datasetId, Guid queryId, EvaluationSets sets, HttpContext context) =>
                NoContent(await sets.DeleteQueryAsync(DatasetId.Parse(datasetId), queryId, context.RequestAborted).ConfigureAwait(false)))
            .WithName("DeleteSavedQuery").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.Edit, WriteScope, Dataset);

        var retrieval = endpoints.MapApiGroup("retrieval", "Retrieval").Protected();
        retrieval.MapPost("/comparison", async (RetrievalComparisonRequest request, EvaluationSets sets, HttpContext context) =>
                (await sets.CompareSettingsAsync(request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("CompareRetrievalSettings").Produces<RetrievalComparisonDto>().RequirePermission(Permission.Read, ReadScope);
    }

    private static IResult NoContent(SharedKernel.Result result) => result.IsSuccess ? Results.NoContent() : result.Error.ToProblem();
}
