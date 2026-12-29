using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Infrastructure.Api;

namespace Prism.Studio.Server.Runs;

/// <summary>The run routes of a workspace (design 08, section 2.4; L09, section 3).</summary>
public sealed class RunEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var runs = endpoints.MapWorkspaceGroup("", "Runs");
        runs.MapPost("/apps/{app}/runs", (HttpContext http, string app, [FromBody] StartRunBody? body, RunRoutes routes, CancellationToken ct) => routes.StartAsync(http, app, body, ct))
            .WithName("StartRun").WithSummary("Starts a run of an app: its event stream, the finished run within wait, or 202.")
            .Produces<RunResult>(StatusCodes.Status200OK).Produces<RunResult>(StatusCodes.Status202Accepted).Produces(StatusCodes.Status200OK, contentType: "text/event-stream")
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status429TooManyRequests).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        runs.MapGet("/runs", (HttpContext http, [AsParameters] RunListParameters query, RunListRoutes routes, CancellationToken ct) => routes.ListAsync(http, query, ct))
            .WithName("ListRuns").WithSummary("The workspace's runs the caller may see, newest first, filtered by app, design, version, starter, status, mode, trigger, period and cost.")
            .Produces<RunPage>().ProducesProblem(StatusCodes.Status400BadRequest);
        runs.MapGet("/runs/{run}/trace", (string run, RunListRoutes routes, CancellationToken ct) => routes.TraceAsync(run, ct))
            .WithName("GetRunTrace").WithSummary("The run's per-node record for the overlay and its tree of steps, assembled from its components' events and records.")
            .Produces<Apps.Tracing.RunTrace>().ProducesProblem(StatusCodes.Status404NotFound);
        runs.MapPost("/runs/{run}/rerun", (HttpContext http, string run, [FromBody] RerunBody? body, RunListRoutes routes, CancellationToken ct) => routes.RerunAsync(http, run, body, ct))
            .WithName("RerunRun").WithSummary("A new run with the same input on the version the run had; for a flow, from its last checkpoint when asked.")
            .Produces<RunView>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        runs.MapGet("/runs/{run}", (HttpContext http, string run, RunRoutes routes, CancellationToken ct) => routes.GetAsync(http, run, ct))
            .WithName("GetRun").WithSummary("A run, with what it waits for.")
            .Produces<RunView>().ProducesProblem(StatusCodes.Status404NotFound);
        runs.MapGet("/runs/{run}/events", (HttpContext http, string run, RunRoutes routes, CancellationToken ct) => routes.EventsAsync(http, run, ct))
            .WithName("GetRunEvents").WithSummary("The run's events as server-sent events, resumed after Last-Event-ID.")
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream").ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status429TooManyRequests);
        foreach (var action in new[] { "cancel", "suspend", "resume" })
        {
            runs.MapPost($"/runs/{{run}}/{action}", (HttpContext http, string run, [FromBody] ControlBody? body, RunRoutes routes, CancellationToken ct) =>
                    routes.ControlAsync(http, run, action, body, ct))
                .WithName(char.ToUpperInvariant(action[0]) + action[1..] + "Run").WithSummary($"Asks the run's component to {action} it.")
                .Produces<RunView>().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);
        }

        runs.MapPost("/runs/{run}/inputs/{requestId}", (HttpContext http, string run, string requestId, [FromBody] AnswerBody? body, RunRoutes routes, CancellationToken ct) =>
                routes.AnswerAsync(http, run, requestId, body, ct))
            .WithName("AnswerRun").WithSummary("Answers the run's question.")
            .Produces<RunView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }
}
