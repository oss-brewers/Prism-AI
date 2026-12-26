using PrismRag.Abstractions.Access;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Infrastructure.Api;
using PrismRag.Ingestion.Application;
using PrismRag.Ingestion.Contracts;

namespace PrismRag.Ingestion.Endpoints;

/// <summary>
/// The routes of custom pipelines (FR-ING-030…033): the pipelines a caller may read, or the built-in ones; a pipeline's
/// draft, checklist, versions, export and import; and a test run on a sample file, as server-sent events of its stages
/// ending with their outputs. Reading takes <c>datasets:read</c>, changing <c>datasets:write</c>.
/// </summary>
internal sealed class PipelineEndpointModule : IEndpointModule
{
    private const string Kind = PipelineResources.Kind;

    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var read = IngestionEndpointModule.ReadScope;
        var write = IngestionEndpointModule.WriteScope;
        var pipelines = endpoints.MapApiGroup("pipelines", "Pipelines").Protected();
        pipelines.MapGet("/", ListAsync).WithName("ListPipelines").Produces<IReadOnlyList<PipelineDto>>().RequirePermission(Permission.Read, read);
        pipelines.MapPost("/", CreateAsync).WithName("CreatePipeline").Produces<PipelineDto>(StatusCodes.Status201Created).RequirePermission(Permission.Create, write);
        pipelines.MapPost("/import", ImportAsync).WithName("ImportPipeline").Produces<ImportPipelineResponse>(StatusCodes.Status201Created).RequirePermission(Permission.Create, write);
        pipelines.MapGet("/{pipelineId}", GetAsync).WithName("GetPipeline").Produces<PipelineDto>().RequirePermission(Permission.Read, read, Kind);
        pipelines.MapPatch("/{pipelineId}", UpdateAsync).WithName("UpdatePipeline").Produces<PipelineDto>().RequirePermission(Permission.Edit, write, Kind).Audited("pipeline.update", Kind, "pipelineId");
        pipelines.MapDelete("/{pipelineId}", DeleteAsync).WithName("DeletePipeline").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.Delete, write, Kind).Audited("pipeline.delete", Kind, "pipelineId");
        pipelines.MapGet("/{pipelineId}/draft", GetDraftAsync).WithName("GetPipelineDraft").Produces<PipelineDraftDto>().RequirePermission(Permission.Read, read, Kind);
        pipelines.MapPut("/{pipelineId}/draft", SaveDraftAsync).WithName("SavePipelineDraft").Produces<PipelineDraftDto>().RequirePermission(Permission.Edit, write, Kind);
        pipelines.MapPost("/{pipelineId}:validate", ValidateAsync).WithName("ValidatePipeline").Produces<PipelineChecklistDto>().RequirePermission(Permission.Read, read, Kind);
        pipelines.MapPost("/{pipelineId}:publish", PublishAsync).WithName("PublishPipeline").Produces<PipelineVersionDto>(StatusCodes.Status201Created).RequirePermission(Permission.Edit, write, Kind);
        pipelines.MapGet("/{pipelineId}/versions", VersionsAsync).WithName("ListPipelineVersions").Produces<IReadOnlyList<PipelineVersionDto>>().RequirePermission(Permission.Read, read, Kind);
        pipelines.MapGet("/{pipelineId}/versions/{number:int}", VersionAsync).WithName("GetPipelineVersion").Produces<PipelineVersionDetailDto>().RequirePermission(Permission.Read, read, Kind);
        pipelines.MapGet("/{pipelineId}/export", ExportAsync).WithName("ExportPipeline").Produces<PipelineExport>().RequirePermission(Permission.Read, read, Kind);
        pipelines.MapPost("/{pipelineId}:test", TestAsync).WithName("TestPipeline").Produces(StatusCodes.Status200OK, contentType: "text/event-stream")
            .RequirePermission(Permission.Edit, write, Kind)
            .WithStreamedBody(_ => PipelineTestRuns.MaximumSampleBytes + 1);
    }

    private static async Task<IResult> ListAsync(string? type, Pipelines pipelines, HttpContext context) =>
        Results.Ok(await pipelines.ListAsync(type, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> CreateAsync(CreatePipelineRequest request, Pipelines pipelines, HttpContext context) =>
        (await pipelines.CreateAsync(request, context.RequestAborted).ConfigureAwait(false))
            .Match(created => Results.Created(new Uri($"/api/v1/pipelines/{created.Id}", UriKind.Relative), created), error => error.ToProblem());

    private static async Task<IResult> ImportAsync(PipelineExport document, Pipelines pipelines, HttpContext context) =>
        (await pipelines.ImportAsync(document, context.RequestAborted).ConfigureAwait(false))
            .Match(imported => Results.Created(new Uri($"/api/v1/pipelines/{imported.Pipeline.Id}", UriKind.Relative), imported), error => error.ToProblem());

    private static async Task<IResult> GetAsync(string pipelineId, Pipelines pipelines, HttpContext context) =>
        (await pipelines.GetAsync(Id(pipelineId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> UpdateAsync(string pipelineId, UpdatePipelineRequest request, Pipelines pipelines, HttpContext context) =>
        (await pipelines.UpdateAsync(Id(pipelineId), request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteAsync(string pipelineId, Pipelines pipelines, HttpContext context) =>
        (await pipelines.DeleteAsync(Id(pipelineId), context.RequestAborted).ConfigureAwait(false)).Match(Results.NoContent, error => error.ToProblem());

    private static async Task<IResult> GetDraftAsync(string pipelineId, Pipelines pipelines, HttpContext context) =>
        (await pipelines.GetDraftAsync(Id(pipelineId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> SaveDraftAsync(string pipelineId, SavePipelineDraftRequest request, Pipelines pipelines, HttpContext context) =>
        (await pipelines.SaveDraftAsync(Id(pipelineId), request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> ValidateAsync(string pipelineId, Pipelines pipelines, HttpContext context) =>
        (await pipelines.ValidateAsync(Id(pipelineId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> PublishAsync(string pipelineId, PublishPipelineRequest? request, Pipelines pipelines, HttpContext context) =>
        (await pipelines.PublishAsync(Id(pipelineId), request ?? new PublishPipelineRequest(), context.RequestAborted).ConfigureAwait(false))
            .Match(version => Results.Created(new Uri($"/api/v1/pipelines/{pipelineId}/versions/{version.Number}", UriKind.Relative), version), error => error.ToProblem());

    private static async Task<IResult> VersionsAsync(string pipelineId, Pipelines pipelines, HttpContext context) =>
        (await pipelines.VersionsAsync(Id(pipelineId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> VersionAsync(string pipelineId, int number, Pipelines pipelines, HttpContext context) =>
        (await pipelines.VersionAsync(Id(pipelineId), number, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> ExportAsync(string pipelineId, int? version, Pipelines pipelines, HttpContext context) =>
        (await pipelines.ExportAsync(Id(pipelineId), version, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    // The body is the sample; its name and the version to test, if not the draft, are in the query.
    private static async Task<IResult> TestAsync(string pipelineId, string? name, int? version, PipelineTestRuns tests, HttpContext context)
    {
        var prepared = await tests.PrepareAsync(Id(pipelineId), version, name, context.Request.Body, context.RequestAborted).ConfigureAwait(false);
        if (prepared.IsFailure)
        {
            return prepared.Error.ToProblem();
        }

        var response = context.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache";
        response.Headers["X-Accel-Buffering"] = "no";
        await tests.RunAsync(
            prepared.Value,
            async testEvent =>
            {
                var data = testEvent.Result is { } result ? JsonSerializer.Serialize(result, _json) : JsonSerializer.Serialize(new { nodeId = testEvent.NodeId }, _json);
                await response.WriteAsync($"event: {testEvent.Type}\ndata: {data}\n\n", context.RequestAborted).ConfigureAwait(false);
                await response.Body.FlushAsync(context.RequestAborted).ConfigureAwait(false);
            },
            context.RequestAborted).ConfigureAwait(false);

        return Results.Empty;
    }

    // The permission filter found the pipeline by this id before the handler ran.
    private static Guid Id(string pipelineId) => Guid.TryParse(pipelineId, out var id) ? id : Guid.Empty;
}
