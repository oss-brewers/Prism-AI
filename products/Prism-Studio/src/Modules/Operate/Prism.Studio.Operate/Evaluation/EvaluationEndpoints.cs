using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Operate.Evaluation;

/// <summary>The routes of evaluation (T11.5; design 08, section 2.5: <c>/evaluation-sets</c>, <c>…/runs</c>, <c>…/comparison</c>).</summary>
public sealed class EvaluationEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var sets = endpoints.MapWorkspaceGroup("evaluation-sets", "Operate");
        sets.MapGet("/", async (EvaluationService evaluation, string? cursor, int? limit, CancellationToken ct) => (await evaluation.ListSetsAsync(cursor, limit ?? 50, ct)).ToHttpResult())
            .WithName("ListEvaluationSets").WithSummary("The workspace's evaluation sets, by slug, each with its latest run.")
            .Produces<Page<EvaluationSetView>>().ProducesProblem(StatusCodes.Status403Forbidden);
        sets.MapPost("/", async (EvaluationService evaluation, IWorkspaceContext context, [FromBody] CreateEvaluationSetBody? body, CancellationToken ct) =>
            {
                var made = await evaluation.CreateSetAsync(body, ct);
                return made.IsSuccess
                    ? Results.Created($"/api/v1/workspaces/{context.RequireWorkspace().Value}/evaluation-sets/{made.Value!.Slug}", made.Value)
                    : made.Error!.ToProblem();
            })
            .WithName("CreateEvaluationSet").WithSummary("Makes an evaluation set for a design the caller may run tests of.")
            .Produces<EvaluationSetView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        sets.MapGet("/{set}", async (EvaluationService evaluation, string set, CancellationToken ct) => (await evaluation.GetSetAsync(set, ct)).ToHttpResult())
            .WithName("GetEvaluationSet").WithSummary("An evaluation set, by identifier or slug.")
            .Produces<EvaluationSetView>().ProducesProblem(StatusCodes.Status404NotFound);
        sets.MapPatch("/{set}", async (EvaluationService evaluation, string set, [FromBody] UpdateEvaluationSetBody? body, CancellationToken ct) =>
                (await evaluation.UpdateSetAsync(set, body, ct)).ToHttpResult())
            .WithName("UpdateEvaluationSet").WithSummary("Renames an evaluation set, or changes its threshold or its graders.")
            .Produces<EvaluationSetView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        sets.MapDelete("/{set}", async (EvaluationService evaluation, string set, CancellationToken ct) =>
            {
                var deleted = await evaluation.DeleteSetAsync(set, ct);
                return deleted.IsSuccess ? Results.NoContent() : deleted.Error!.ToProblem();
            })
            .WithName("DeleteEvaluationSet").WithSummary("Deletes an evaluation set with its cases and runs.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);

        sets.MapGet("/{set}/cases", async (EvaluationService evaluation, string set, string? cursor, int? limit, CancellationToken ct) =>
                (await evaluation.ListCasesAsync(set, cursor, limit ?? 50, ct)).ToHttpResult())
            .WithName("ListEvaluationCases").WithSummary("A set's cases in order, in the form of PrismAI.Agents.Evaluation.")
            .Produces<Page<EvaluationCaseView>>().ProducesProblem(StatusCodes.Status404NotFound);
        sets.MapPost("/{set}/cases", async (EvaluationService evaluation, string set, [FromBody] JsonElement? body, CancellationToken ct) =>
            {
                var added = await evaluation.AddCaseAsync(set, body, ct);
                return added.IsSuccess ? Results.Json(added.Value, statusCode: StatusCodes.Status201Created) : added.Error!.ToProblem();
            })
            .WithName("AddEvaluationCase").WithSummary("Adds a case, {\"id\", \"input\", \"history\", \"tags\", \"expect\"}, after the set's last.")
            .Produces<EvaluationCaseView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status409Conflict);
        sets.MapPut("/{set}/cases/{key}", async (EvaluationService evaluation, string set, string key, [FromBody] JsonElement? body, CancellationToken ct) =>
                (await evaluation.ReplaceCaseAsync(set, key, body, ct)).ToHttpResult())
            .WithName("ReplaceEvaluationCase").WithSummary("Puts a case, {\"id\", \"input\", \"history\", \"tags\", \"expect\", \"enabled\"}, in the place of one the set has; enabled switches it on or off.")
            .Produces<EvaluationCaseView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        sets.MapDelete("/{set}/cases/{key}", async (EvaluationService evaluation, string set, string key, CancellationToken ct) =>
            {
                var deleted = await evaluation.DeleteCaseAsync(set, key, ct);
                return deleted.IsSuccess ? Results.NoContent() : deleted.Error!.ToProblem();
            })
            .WithName("DeleteEvaluationCase").WithSummary("Deletes a case by its identifier within the set.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);
        sets.MapPost("/{set}/cases:import", async (EvaluationService evaluation, string set, [FromBody] ImportEvaluationCasesBody? body, CancellationToken ct) =>
                (await evaluation.ImportAsync(set, body, ct)).ToHttpResult())
            .WithName("ImportEvaluationCases").WithSummary("Imports the component's .json or .jsonl file of cases, after the set's cases or in their place.")
            .Produces<EvaluationImportView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status409Conflict);
        sets.MapGet("/{set}/cases:export", async (EvaluationService evaluation, string set, string? format, CancellationToken ct) =>
            {
                var exported = await evaluation.ExportAsync(set, format, ct);
                return exported.IsSuccess
                    ? Results.File(Encoding.UTF8.GetBytes(exported.Value.Text), exported.Value.MediaType, exported.Value.FileName)
                    : exported.Error!.ToProblem();
            })
            .WithName("ExportEvaluationCases").WithSummary("The set as the component's JSON Lines, one case on each line; or, with format=json, one set object.")
            .Produces(StatusCodes.Status200OK, contentType: "application/x-ndjson").ProducesProblem(StatusCodes.Status404NotFound);
        sets.MapPost("/{set}/cases:from-run", async (EvaluationService evaluation, string set, [FromBody] SaveRunAsCaseBody? body, CancellationToken ct) =>
            {
                var saved = await evaluation.SaveRunAsCaseAsync(set, body, ct);
                return saved.IsSuccess ? Results.Json(saved.Value, statusCode: StatusCodes.Status201Created) : saved.Error!.ToProblem();
            })
            .WithName("SaveRunAsEvaluationCase").WithSummary("Saves a run as a case: its input and, after the builder's correction, what is expected.")
            .Produces<EvaluationCaseView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);

        sets.MapGet("/{set}/runs", async (EvaluationService evaluation, string set, string? cursor, int? limit, CancellationToken ct) =>
                (await evaluation.ListRunsAsync(set, cursor, limit ?? 50, ct)).ToHttpResult())
            .WithName("ListEvaluationRuns").WithSummary("A set's runs, newest first.")
            .Produces<Page<EvaluationRunView>>().ProducesProblem(StatusCodes.Status404NotFound);
        sets.MapPost("/{set}/runs", async (EvaluationService evaluation, IWorkspaceContext context, string set, [FromBody] StartEvaluationRunBody? body, CancellationToken ct) =>
            {
                var started = await evaluation.StartRunAsync(set, body, ct);
                return started.IsSuccess
                    ? Results.Accepted($"/api/v1/workspaces/{context.RequireWorkspace().Value}/evaluation-sets/{started.Value!.Set}/runs/{started.Value.Id:D}", started.Value)
                    : started.Error!.ToProblem();
            })
            .WithName("StartEvaluationRun").WithSummary("Runs the set against a version of its design or its draft: each case a test run, at most four at a time.")
            .Produces<EvaluationRunView>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        sets.MapGet("/{set}/runs/{run:guid}", async (EvaluationService evaluation, string set, Guid run, CancellationToken ct) => (await evaluation.GetRunAsync(set, run, ct)).ToHttpResult())
            .WithName("GetEvaluationRun").WithSummary("A run of the set with its results case by case: passed or failed, why, cost, duration and the run.")
            .Produces<EvaluationRunView>().ProducesProblem(StatusCodes.Status404NotFound);
        sets.MapPost("/{set}/runs/{run:guid}:cancel", async (EvaluationService evaluation, string set, Guid run, CancellationToken ct) =>
            {
                var cancelled = await evaluation.CancelRunAsync(set, run, ct);
                return cancelled.IsSuccess ? Results.Accepted(value: cancelled.Value) : cancelled.Error!.ToProblem();
            })
            .WithName("CancelEvaluationRun").WithSummary("Cancels a run: the cases still to start and those in flight.")
            .Produces<EvaluationRunView>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status404NotFound);
        sets.MapGet("/{set}/comparison", async (EvaluationService evaluation, string set, string? from, string? to, CancellationToken ct) =>
                (await evaluation.CompareAsync(set, from, to, ct)).ToHttpResult())
            .WithName("CompareEvaluationRuns").WithSummary("Two runs of the set side by side, case by case: a case that passed and now fails comes first.")
            .Produces<EvaluationComparisonView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
    }
}
