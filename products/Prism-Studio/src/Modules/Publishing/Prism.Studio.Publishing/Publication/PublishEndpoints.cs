using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Infrastructure.Api;

namespace Prism.Studio.Publishing.Publication;

/// <summary>The publication's route (L09, section 2.3): <c>201</c> with a new version, <c>200</c> with the latest when the draft equals it; and a context
/// layer's activation (T10.4; L04, section 10). A publication may name apps of the design to set live on the version (<c>setLive</c>): the version
/// and every app's switch are one transaction, and a refusal of any app (its permission, its design, its evaluation gates) publishes nothing.</summary>
public sealed class PublishEndpoints : IEndpointModule
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var solutions = endpoints.MapWorkspaceGroup("solutions", "Publishing");
        solutions.MapPost("/{solution}/designs/{design}:publish", PublishAsync)
            .WithName("PublishDesign")
            .WithSummary("Publishes a design's draft as its next version, or answers the latest when the draft equals it; with setLive, sets the apps named live on the version in the same transaction, or publishes nothing.")
            .Produces<PublicationView>(StatusCodes.Status201Created).Produces<PublicationView>().Produces<PendingChange>(StatusCodes.Status202Accepted)
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        solutions.MapPost("/{solution}/releases", async (Publisher publisher, string solution, [FromBody] ReleaseBody? body, CancellationToken ct) =>
            {
                var result = await publisher.ReleaseAsync(solution, body, ct);
                return result.IsSuccess ? Results.Json(result.Value, Web, statusCode: StatusCodes.Status201Created) : result.Error!.ToProblem();
            })
            .WithName("PublishRelease").WithSummary("Publishes several designs of a solution together, in the order they name each other, or none of them.")
            .Produces<ReleaseView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        solutions.MapPost("/{solution}/designs/{design}:activate", async (ContextActivation activation, string solution, string design, [FromBody] ActivateBody? body,
                CancellationToken ct) =>
            {
                var result = await activation.ActivateAsync(solution, design, body, ct);
                return result.IsSuccess ? Results.Json(result.Value, Web) : result.Error!.ToProblem();
            })
            .WithName("ActivateContextLayer")
            .WithSummary("Makes a context layer's version current in Prism-RAG; for every document, first answers what would be ingested again unless confirmed.")
            .Produces<ActivationView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static async Task<IResult> PublishAsync(Publisher publisher, SecondApproval approval, string solution, string design, [FromBody] PublishBody? body, HttpContext http,
        CancellationToken ct)
    {
        // A workspace whose publishing rules ask for a second person: the publication waits in the inbox.
        if (await approval.RequiredAsync(ct))
        {
            var pending = await approval.RequestAsync(solution, design, body, ct);
            return pending.IsSuccess ? Results.Json(pending.Value, Web, statusCode: StatusCodes.Status202Accepted) : pending.Error!.ToProblem();
        }

        var key = http.Request.Headers["Idempotency-Key"].ToString();
        if (key.Length > 200)
        {
            var message = "An Idempotency-Key is at most 200 characters.";
            return new Error("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError("Idempotency-Key", "invalid", message)] }.ToProblem();
        }

        var result = await publisher.PublishAsync(solution, design, body, key.Length > 0 ? key : null, ct);
        return result.IsSuccess
            ? Results.Json(result.Value, Web, statusCode: result.Value!.Unchanged ? StatusCodes.Status200OK : StatusCodes.Status201Created)
            : result.Error!.ToProblem();
    }
}
