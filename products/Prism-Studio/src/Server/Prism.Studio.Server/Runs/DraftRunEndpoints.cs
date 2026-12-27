using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Apps.Running;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Publishing.Publication;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Server.Runs;

/// <summary>What a builder gives a test run of a draft: the hash of the draft and the message.</summary>
public sealed record DraftRunBody
{
    /// <summary>The hash of the draft the builder looked at.</summary>
    public string? DraftHash { get; init; }

    /// <summary>The message.</summary>
    public DraftRunInput? Input { get; init; }
}

/// <summary>A test run's message.</summary>
public sealed record DraftRunInput
{
    /// <summary>The text.</summary>
    public string? Text { get; init; }
}

/// <summary>A node run alone: the hash of the draft and the node's input, given by hand or taken from an earlier run's trace.</summary>
public sealed record NodeRunBody
{
    /// <summary>The hash of the draft.</summary>
    public string? DraftHash { get; init; }

    /// <summary>The node's input.</summary>
    public System.Text.Json.JsonElement? Input { get; init; }
}

/// <summary>Runs from the canvas (T6.6; L04, section 9; L07, section 8): a draft is published as a test, whose artefacts expire in an hour, and run
/// as the builder with the mode <c>test</c>; the answer is the run's event stream. A node runs alone in a flow, which runs from T7.</summary>
public sealed class DraftRunEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var solutions = endpoints.MapWorkspaceGroup("solutions", "Runs");
        solutions.MapPost("/{solution}/designs/{design}/draft:run", RunAsync)
            .WithName("RunDraft").WithSummary("Publishes the draft as a test and runs it as the builder: the run's event stream.")
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream").ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status501NotImplemented);
        solutions.MapPost("/{solution}/designs/{design}/draft/nodes/{node}:run", (string solution, string design, string node, [FromBody] NodeRunBody? body) =>
                StudioErrors.Create(StudioErrors.PlaneUnsupported, "A node runs alone in a flow, which runs from T7.").ToProblem())
            .WithName("RunDraftNode").WithSummary("Runs one node of a flow's draft alone, with input given by hand or from an earlier run's trace (from T7).")
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream").ProducesProblem(StatusCodes.Status501NotImplemented);
    }

    private static async Task<IResult> RunAsync(Publisher publisher, AppRunner runner, RunRoutes routes, IWorkspaceContext context, string solution, string design,
        [FromBody] DraftRunBody? body, HttpContext http, CancellationToken ct)
    {
        if (body?.Input?.Text is not { Length: > 0 } text)
        {
            const string message = "A test run needs a message.";
            return new Error("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError("input.text", "invalid", message)] }.ToProblem();
        }

        var test = await publisher.TestAsync(solution, design, body.DraftHash, ct);
        if (!test.IsSuccess)
        {
            return test.Error!.ToProblem();
        }

        var started = await runner.StartTestAsync(new DesignTestRun(context.RequirePrincipal(), test.Value!.Design.Id, test.Value.Entry, text), ct);
        return started.IsSuccess ? await routes.StreamTestAsync(http, started.Value!.Principal, started.Value.Run, ct) : started.Error!.ToProblem();
    }
}
