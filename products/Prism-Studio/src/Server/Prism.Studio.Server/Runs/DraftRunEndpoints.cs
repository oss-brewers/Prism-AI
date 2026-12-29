using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Apps.Running;
using Prism.Studio.Apps.Tracing;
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

/// <summary>A node run alone (L09, section 3.11): the hash of the draft and the node's input, given by hand or taken from an earlier run's trace.</summary>
public sealed record NodeRunBody
{
    /// <summary>The hash of the draft.</summary>
    public string? DraftHash { get; init; }

    /// <summary>The node's input: the values of what its configuration refers to, by reference root, such as
    /// <c>{ "lookup": { "body": { "status": "shipped" } }, "sys": { "query": "Where is A-1009?" }, "conv": { "tier": "gold" } }</c>. A value given here
    /// replaces the one the trace of <c>fromRun</c> gives for its root.</summary>
    public JsonElement? Input { get; init; }

    /// <summary>An earlier run of this design, whose trace gives the input: each node's last recorded output under its id, begin's holding the
    /// run's query.</summary>
    public string? FromRun { get; init; }
}

/// <summary>Runs from the canvas (T6.6; L04, section 9; L07, section 8): a draft is published as a test, whose artefacts expire in an hour, and run
/// as the builder with the mode <c>test</c>; the answer is the run's event stream. One node of a flow's draft runs alone the same way, cut out into a
/// flow of its own with its input given by hand or taken from an earlier run's trace (L09, section 3.11).</summary>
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
        solutions.MapPost("/{solution}/designs/{design}/draft/nodes/{node}:run", RunNodeAsync)
            .WithName("RunDraftNode").WithSummary("Runs one node of a flow's draft alone, with input given by hand or from an earlier run's trace: the run's event stream.")
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream").ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status501NotImplemented);
    }

    /// <summary>The input an earlier run's trace gives a node run alone: each node's last recorded output, under its id; a value given by hand replaces
    /// the trace's for its root.</summary>
    /// <param name="trace">The earlier run's trace.</param>
    /// <param name="byHand">The values given by hand, by reference root.</param>
    internal static JsonElement InputFrom(RunTrace trace, JsonElement byHand)
    {
        ArgumentNullException.ThrowIfNull(trace);
        var values = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var node in trace.Nodes)
        {
            if (node.Activations.LastOrDefault(a => a.Output is not null) is { Output: { } output })
            {
                values[node.NodeId] = output;
            }
        }

        if (byHand.ValueKind == JsonValueKind.Object)
        {
            foreach (var given in byHand.EnumerateObject())
            {
                values[given.Name] = given.Value;
            }
        }

        return JsonSerializer.SerializeToElement(values);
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

    // A node of a flow's draft alone (L09, section 3.11): its input from an earlier run's trace, which the caller must be able to read with its content,
    // and by hand; the node cut out and published as a test; then run as the builder, as a draft's test run is.
    private static async Task<IResult> RunNodeAsync(Publisher publisher, AppRunner runner, RunRoutes routes, RunListRoutes runs, IWorkspaceContext context, string solution,
        string design, string node, [FromBody] NodeRunBody? body, HttpContext http, CancellationToken ct)
    {
        var input = body?.Input ?? default;
        if (input.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null or JsonValueKind.Object))
        {
            const string message = "The input is an object of values by reference root.";
            return new Error("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError("input", "invalid", message)] }.ToProblem();
        }

        Guid? from = null;
        if (body?.FromRun is { Length: > 0 } run)
        {
            var read = await runs.ReadTraceAsync(run, ct);
            if (read.IsFailure)
            {
                return read.Error!.ToProblem();
            }

            if (read.Value.Trace.ContentHidden)
            {
                return StudioErrors.Create(StudioErrors.AuthForbidden, "The run's content, which the node's input would be taken from, is not the caller's to read.").ToProblem();
            }

            input = InputFrom(read.Value.Trace, input);
            from = read.Value.Link.Design;
        }

        var test = await publisher.TestNodeAsync(solution, design, body?.DraftHash, node, input, from, ct);
        if (!test.IsSuccess)
        {
            return test.Error!.ToProblem();
        }

        var started = await runner.StartTestAsync(new DesignTestRun(context.RequirePrincipal(), test.Value!.Design.Id, test.Value.Entry, test.Value.Query), ct);
        return started.IsSuccess ? await routes.StreamTestAsync(http, started.Value!.Principal, started.Value.Run, ct) : started.Error!.ToProblem();
    }
}
