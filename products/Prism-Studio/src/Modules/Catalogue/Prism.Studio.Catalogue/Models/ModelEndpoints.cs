using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel;
using Prism.Studio.Kernel.Paging;
using Prism.Studio.Planes;

namespace Prism.Studio.Catalogue.Models;

/// <summary>The model routes and the playground (design 08, section 2.3; L09): a view over the model plane.</summary>
public sealed class ModelEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var models = endpoints.MapWorkspaceGroup("models", "Catalogue");
        models.MapGet("/settings", async (ModelSettingsService service, HttpContext http, CancellationToken ct) => Tagged(http, await service.GetSettingsAsync(ct)))
            .WithName("GetModelSettings").WithSummary("The workspace's model settings in Prism Gateway, with their version as the entity tag and the quotas in force.")
            .Produces<ModelSettingsView>().ProducesProblem(StatusCodes.Status403Forbidden);
        models.MapPut("/settings", async (ModelSettingsService service, HttpContext http, [FromBody] ModelSettingsChange? body, CancellationToken ct) =>
                Tagged(http, await service.PutSettingsAsync(body, VersionOf(http.Request.Headers.IfMatch), ct)))
            .WithName("PutModelSettings").WithSummary("Writes the model settings against the version they were read at; a connection's credential goes to the secret store.")
            .Produces<ModelSettingsView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        models.MapPost("/connections/{name}:check", async (ModelSettingsService service, string name, CancellationToken ct) => (await service.CheckAsync(name, ct)).ToHttpResult())
            .WithName("CheckModelConnection").WithSummary("Checks a connection with the workspace's credential: the provider's answer, never the credential.")
            .Produces<ConnectionCheckView>().ProducesProblem(StatusCodes.Status403Forbidden);
        models.MapGet("/quotas", async (ModelSettingsService service, CancellationToken ct) => (await service.GetQuotasAsync(ct)).ToHttpResult())
            .WithName("GetModelQuotas").WithSummary("The operator's quotas for the workspace, the workspace's own cap within them, and what has been used.")
            .Produces<ModelQuotasView>().ProducesProblem(StatusCodes.Status403Forbidden);
        models.MapPut("/quotas", async (ModelSettingsService service, [FromBody] ModelQuotaLimits? body, CancellationToken ct) => (await service.PutQuotasAsync(body, ct)).ToHttpResult())
            .WithName("PutModelQuotas").WithSummary("Sets the workspace's own cap on tokens and cost, which cannot be above the operator's.")
            .Produces<ModelQuotasView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        models.MapGet("/catalogue", async (ModelSettingsService service, string? kind, string? target, CancellationToken ct) => (await service.ListModelsAsync(kind, target, ct)).ToHttpResult())
            .WithName("ListModels").WithSummary("The models the workspace may choose, with kind, capabilities and price; with a target, what it resolves to.")
            .Produces<Page<ModelEntryView>>().ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        models.MapGet("/routes", async (ModelSettingsService service, CancellationToken ct) => (await service.ListTargetsAsync(ct)).ToHttpResult())
            .WithName("ListModelTargets").WithSummary("The routes with their fallbacks and the defaults by kind, which a design chooses a model by.")
            .Produces<Page<ModelTargetView>>();

        endpoints.MapWorkspaceGroup("playground", "Catalogue").MapPost("/completions", PlayAsync)
            .WithName("RunPlayground").WithSummary("Sends one prompt to up to four models at once, each answer streamed on its own channel with its tokens, cost and time.")
            .Produces(StatusCodes.Status200OK, contentType: "text/event-stream").ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity);
    }

    private static async Task PlayAsync(PlaygroundService playground, HttpContext http, [FromBody] PlaygroundBody? body, CancellationToken ct)
    {
        var request = await playground.PrepareAsync(body, ct);
        if (request.IsFailure)
        {
            await request.Error!.ToProblem().ExecuteAsync(http);
            return;
        }

        await playground.StreamAsync(http.Response, request.Value, ct);
    }

    private static IResult Tagged(HttpContext http, Result<ModelSettingsView> result)
    {
        if (result.IsSuccess)
        {
            http.Response.Headers.ETag = $"\"{result.Value.Version.ToString(CultureInfo.InvariantCulture)}\"";
        }

        return result.ToHttpResult();
    }

    /// <summary>The version an <c>If-Match</c> header names: <c>"3"</c> or <c>3</c>; null when there is none.</summary>
    internal static int? VersionOf(string? ifMatch) =>
        ifMatch is { Length: > 0 } text && int.TryParse(text.Trim().Trim('"'), NumberStyles.None, CultureInfo.InvariantCulture, out var version) ? version : null;
}
