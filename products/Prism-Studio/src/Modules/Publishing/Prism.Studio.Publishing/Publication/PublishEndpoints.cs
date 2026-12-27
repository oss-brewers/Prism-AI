using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Infrastructure.Api;

namespace Prism.Studio.Publishing.Publication;

/// <summary>The publication's route (L09, section 2.3): <c>201</c> with a new version, <c>200</c> with the latest when the draft equals it.</summary>
public sealed class PublishEndpoints : IEndpointModule
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var solutions = endpoints.MapWorkspaceGroup("solutions", "Publishing");
        solutions.MapPost("/{solution}/designs/{design}:publish", PublishAsync)
            .WithName("PublishDesign").WithSummary("Publishes a design's draft as its next version, or answers the latest when the draft equals it.")
            .Produces<PublicationView>(StatusCodes.Status201Created).Produces<PublicationView>()
            .ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task<IResult> PublishAsync(Publisher publisher, string solution, string design, [FromBody] PublishBody? body, HttpContext http, CancellationToken ct)
    {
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
