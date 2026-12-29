using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Design.Designs;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel.Paging;

namespace Prism.Studio.Design.Gallery;

/// <summary>The routes of the gallery (T12.2; design 08, section 2.2): <c>GET /gallery</c>, <c>POST /solutions:from-template</c>, and a workspace's own
/// templates, <c>POST /gallery</c> and <c>DELETE /gallery/{template}</c>.</summary>
public sealed class GalleryEndpoints : IEndpointModule
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var group = endpoints.MapWorkspaceGroup(string.Empty, "Design");
        group.MapGet("/gallery", async (GalleryService gallery, string? kind, CancellationToken ct) => (await gallery.ListAsync(kind, ct)).ToHttpResult())
            .WithName("ListGallery").WithSummary("The templates of the gallery the deployment offers, those of an entry design's kind when one is given.")
            .Produces<Page<GalleryTemplateView>>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
        group.MapPost("/gallery", async (GalleryService gallery, [FromBody] AddTemplateBody? body, CancellationToken ct) => Created(await gallery.AddAsync(body, ct)))
            .WithName("AddGalleryTemplate").WithSummary("Adds a template of the workspace's own from a solution's package.")
            .Produces<GalleryTemplateView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        group.MapDelete("/gallery/{template}", async (GalleryService gallery, string template, CancellationToken ct) =>
                await gallery.RemoveAsync(template, ct) is var removed && removed.IsSuccess ? Results.NoContent() : removed.Error.ToProblem())
            .WithName("RemoveGalleryTemplate").WithSummary("Removes a template of the workspace's own.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        group.MapPost("/solutions:from-template", async (GalleryService gallery, [FromBody] FromTemplateBody? body, CancellationToken ct) => Created(await gallery.CreateFromTemplateAsync(body, ct)))
            .WithName("CreateSolutionFromTemplate").WithSummary("Creates a solution from a template of the gallery: its package imported with the mapping given, its designs as drafts.")
            .Produces<SolutionView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static IResult Created<T>(Result<T> result) => result.IsSuccess ? Results.Json(result.Value, Web, statusCode: StatusCodes.Status201Created) : result.Error.ToProblem();
}
