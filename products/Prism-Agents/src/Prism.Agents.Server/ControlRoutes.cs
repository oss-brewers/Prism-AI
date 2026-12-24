using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Approvals;
using Prism.Agents.Hosting;

namespace Prism.Agents.Server;

/// <summary>The routes that steer a run (design 11, section 9; design 08, section 4): the approval request in full, an approver's edit and the
/// decision, the answer to a question, the queue of approvals, and cancel, suspend and resume. Each is one call of <see cref="IRunControl"/> or
/// <see cref="IApprovalQueue"/>, which check the tenant and the permission themselves.</summary>
internal static class ControlRoutes
{
    public static void Map(RouteGroupBuilder group, ServerContext server)
    {
        group.MapGet("/runs/{runId}/approvals/{requestId}", async (HttpContext http, string runId, string requestId) =>
            {
                var spec = await Control(http).GetApprovalRequestAsync(http.User, ServerRequest.RunOf(runId), ServerRequest.RequestOf(requestId), http.RequestAborted);
                return spec is null
                    ? ServerProblems.From(http, AgentErrorCodes.RunNotWaiting, $"The run '{runId}' has no call that waits under the request '{requestId}'.")
                    : Results.Json(spec, ServerJson.Options);
            })
            .WithName("GetApprovalRequest").WithTags("Approvals")
            .WithSummary("What an approver is shown for a call that waits, built from the journal; the arguments only with runs.read_content. Needs approvals.decide.")
            .Produces(StatusCodes.Status200OK, contentType: "application/json").ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPut("/runs/{runId}/approvals/{requestId}", async (HttpContext http, string runId, string requestId) =>
            {
                var arguments = await ServerRequest.ReadObjectAsync(http, server);
                var sha256 = await Control(http).ProposeArgumentsAsync(http.User, ServerRequest.RunOf(runId), ServerRequest.RequestOf(requestId), arguments, http.RequestAborted);
                return Results.Json(new ProposedArguments(sha256), ServerJson.Options);
            })
            .WithName("ProposeApprovalArguments").WithTags("Approvals")
            .WithSummary("An approver's edit of the arguments of a call that waits: checked against the tool's schema and kept with the call; returns its SHA-256, which a decision through Prism AI Workflow's queue carries. Needs approvals.decide.")
            .Accepts<JsonElement>("application/json").Produces<ProposedArguments>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapPost("/runs/{runId}/approvals/{requestId}", async (HttpContext http, string runId, string requestId) =>
            {
                var body = await ServerRequest.ReadObjectAsync(http, server);
                await Control(http).DecideAsync(http.User, ServerRequest.RunOf(runId), ServerRequest.RequestOf(requestId), Outcome(http, body), http.RequestAborted);
                return Results.NoContent();
            })
            .WithName("DecideApproval").WithTags("Approvals")
            .WithSummary("Decides a call that waits for approval, as the caller: approve, approve with edited arguments, or reject with a reason. Needs approvals.decide; the approver rules apply.")
            .Accepts<DecisionBody>("application/json").Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        group.MapGet("/approvals", async (HttpContext http, string? limit) =>
            {
                // The permission first, as on every route, and then whether the run host keeps a queue at all.
                await http.RequestServices.GetRequiredService<Security.IPermissionGate>().DemandAsync(http.User, http.Tenant(), Security.Permissions.ApprovalsDecide, null, http.RequestAborted);
                var items = await http.RequestServices.GetRequiredService<IApprovalQueue>().ListAsync(http.User, RunRoutes.Limit(limit), http.RequestAborted);
                return Results.Json(new { items }, ServerJson.Options);
            })
            .WithName("ListApprovals").WithTags("Approvals")
            .WithSummary("The pending approvals of the caller's tenant that the approver rules let the caller decide, oldest first, without arguments. Needs approvals.decide, and a run host that keeps a queue.")
            .Produces(StatusCodes.Status200OK, contentType: "application/json").ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status501NotImplemented);

        group.MapPost("/runs/{runId}/inputs/{requestId}", async (HttpContext http, string runId, string requestId) =>
            {
                var body = await ServerRequest.ReadObjectAsync(http, server);
                if (!body.TryGetProperty("answer", out var answer))
                {
                    throw ServerRequest.Invalid("'answer' is required.");
                }

                await Control(http).AnswerAsync(http.User, ServerRequest.RunOf(runId), ServerRequest.RequestOf(requestId), answer, http.RequestAborted);
                return Results.NoContent();
            })
            .WithName("AnswerQuestion").WithTags("Runs")
            .WithSummary("Answers a question the run asked, as the caller; the answer is checked against the question's schema. Needs runs.answer, or the run's own user.")
            .Accepts<AnswerBody>("application/json").Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        MapControl(group, server, "cancel", "CancelRun", "Cancels the run; it ends cancelled. A second cancellation changes nothing. Needs runs.cancel.",
            (control, http, run, reason) => control.CancelAsync(http.User, run, reason, http.RequestAborted));
        MapControl(group, server, "suspend", "SuspendRun", "Suspends the run: the step in flight finishes, and no other starts until it is resumed. Needs runs.suspend.",
            (control, http, run, reason) => control.SuspendAsync(http.User, run, reason, http.RequestAborted));
        MapControl(group, server, "resume", "ResumeRun", "Resumes a suspended run. Needs runs.suspend.",
            (control, http, run, reason) => control.ResumeAsync(http.User, run, reason, http.RequestAborted));
    }

    private static void MapControl(RouteGroupBuilder group, ServerContext server, string verb, string name, string summary,
        Func<IRunControl, HttpContext, RunId, string?, ValueTask> act) =>
        group.MapPost($"/runs/{{runId}}/{verb}", async (HttpContext http, string runId) =>
            {
                var run = ServerRequest.RunOf(runId);
                var body = await ServerRequest.ReadOptionalObjectAsync(http, server);
                await act(Control(http), http, run, ServerRequest.String(body, "reason"));
                return Results.Accepted();
            })
            .WithName(name).WithTags("Runs").WithSummary(summary)
            .Accepts<ReasonBody>("application/json").Produces(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status501NotImplemented);

    private static IRunControl Control(HttpContext http) => http.RequestServices.GetRequiredService<IRunControl>();

    // The decision is recorded as the caller's, whatever the body says (IRunControl.DecideAsync).
    private static ApprovalOutcome Outcome(HttpContext http, JsonElement body)
    {
        var decider = ServerRequest.Actor(http.User);
        var reason = ServerRequest.String(body, "reason");
        var edited = body.TryGetProperty("arguments", out var arguments) && arguments.ValueKind != JsonValueKind.Null ? arguments : (JsonElement?)null;
        return ServerRequest.String(body, "decision") switch
        {
            "approve" when edited is { ValueKind: JsonValueKind.Object } edit => ApprovalOutcome.ApproveWithEdit(decider, edit, reason),
            "approve" when edited is null => ApprovalOutcome.Approve(decider, reason),
            "approve" => throw ServerRequest.Invalid("'arguments' must be an object."),
            "reject" => ApprovalOutcome.Reject(decider, reason),
            _ => throw ServerRequest.Invalid("'decision' is 'approve' or 'reject'."),
        };
    }
}

/// <summary>A decision on an approval.</summary>
/// <param name="Decision"><c>approve</c> or <c>reject</c>.</param>
/// <param name="Reason">Why, which the model reads with a rejection.</param>
/// <param name="Arguments">The arguments the call should run with, where the rule allows an edit.</param>
internal sealed record DecisionBody(string Decision, string? Reason, JsonElement? Arguments);

/// <summary>An answer to a question.</summary>
/// <param name="Answer">The answer, any JSON value.</param>
internal sealed record AnswerBody(JsonElement Answer);

/// <summary>The reason of a control, for the record.</summary>
/// <param name="Reason">Why.</param>
internal sealed record ReasonBody(string? Reason);

/// <summary>The hash of an approver's edit.</summary>
/// <param name="ArgumentsSha256">The SHA-256 of the arguments' canonical JSON.</param>
internal sealed record ProposedArguments(string ArgumentsSha256);
