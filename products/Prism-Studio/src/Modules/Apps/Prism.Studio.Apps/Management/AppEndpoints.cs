using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel.Paging;

namespace Prism.Studio.Apps.Management;

/// <summary>The routes of apps and their live versions (T9.3; design 08, section 2.4; L09, section 3.5).</summary>
public sealed class AppEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var apps = endpoints.MapWorkspaceGroup("apps", "Apps");
        apps.MapGet("/", async (AppService service, string? cursor, int? limit, CancellationToken ct) => (await service.ListAsync(cursor, Math.Clamp(limit ?? 50, 1, 200), ct)).ToHttpResult())
            .WithName("ListApps").WithSummary("The apps the caller may see, by slug, each with its live version, its design's latest version and whether they differ.")
            .Produces<Page<AppInfoView>>();
        apps.MapPost("/", async (AppService service, [FromBody] CreateAppBody? body, CancellationToken ct) =>
            {
                var made = await service.CreateAsync(body, ct);
                return made.IsSuccess ? Results.Created($"{made.Value!.Slug}", made.Value) : made.Error!.ToProblem();
            })
            .WithName("CreateApp").WithSummary("Makes an app of a kind for a design, owned by the caller; it is not live until a version is made live.")
            .Produces<AppInfoView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
        apps.MapGet("/{app}", async (AppService service, string app, CancellationToken ct) => WithEtag(await service.GetAsync(app, ct)))
            .WithName("GetApp").WithSummary("An app, by identifier or slug.").Produces<AppInfoView>().ProducesProblem(StatusCodes.Status404NotFound);
        apps.MapPatch("/{app}", async (AppService service, string app, [FromBody] UpdateAppBody? body, CancellationToken ct) => WithEtag(await service.UpdateAsync(app, body, ct)))
            .WithName("UpdateApp").WithSummary("Renames an app, disables or enables it, or changes who may use it.")
            .Produces<AppInfoView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        apps.MapDelete("/{app}", async (AppService service, string app, CancellationToken ct) =>
            {
                var deleted = await service.DeleteAsync(app, ct);
                return deleted.IsSuccess ? Results.NoContent() : deleted.Error!.ToProblem();
            })
            .WithName("DeleteApp").WithSummary("Deletes an app, with its sessions and the history of its live version.")
            .Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
        apps.MapPut("/{app}/live", SetLiveAsync)
            .WithName("SetAppLive").WithSummary("Makes a version of the app's design live, or rolls back to an earlier one; 202 where the workspace asks for a second approver.")
            .Produces<AppInfoView>().Produces<PendingLiveView>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict)
            .ProducesProblem(StatusCodes.Status412PreconditionFailed).ProducesProblem(StatusCodes.Status422UnprocessableEntity);
        apps.MapGet("/{app}/live/history", async (LiveVersions live, string app, string? cursor, int? limit, CancellationToken ct) =>
                (await live.HistoryAsync(app, cursor, Math.Clamp(limit ?? 50, 1, 200), ct)).ToHttpResult())
            .WithName("AppLiveHistory").WithSummary("What was live when, newest first: each change of the app's live version, with who made it, who approved it and why.")
            .Produces<Page<LiveHistoryView>>().ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static async Task<IResult> SetLiveAsync(LiveVersions live, string app, [FromBody] SetLiveBody? body, HttpContext http, CancellationToken ct)
    {
        var result = await live.SetAsync(app, body, http.Request.Headers.IfMatch.ToString(), ct);
        if (!result.IsSuccess)
        {
            return result.Error!.ToProblem();
        }

        if (result.Value!.Pending is { } pending)
        {
            return Results.Json(pending, statusCode: StatusCodes.Status202Accepted);
        }

        http.Response.Headers.ETag = result.Value.App!.Etag;
        return Results.Ok(result.Value.App);
    }

    private static IResult WithEtag(Result<AppInfoView> result) =>
        result.IsSuccess ? new Tagged(result.Value!) : result.Error!.ToProblem();

    private sealed class Tagged(AppInfoView app) : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            ArgumentNullException.ThrowIfNull(httpContext);
            httpContext.Response.Headers.ETag = app.Etag;
            return Results.Ok(app).ExecuteAsync(httpContext);
        }
    }
}

/// <summary>The registration of the management of apps and their live versions (T9.3), for the host that serves Studio's API.</summary>
public static class AppManagementServiceCollectionExtensions
{
    /// <summary>Adds the routes of apps and their live versions, and the live versions' pending changes to the inbox.</summary>
    public static IServiceCollection AddPrismStudioAppManagement(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IEvaluationResults, NoEvaluationResults>();
        services.TryAddScoped<AppService>();

        // The apps a grant names (L08, section 3.2).
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Workspaces.IResourceDirectory, AppResourceDirectory>());

        // The module's part of the search of a workspace (L10, section 8).
        services.TryAddEnumerable(ServiceDescriptor.Scoped<Workspaces.IWorkspaceSearchSource, AppSearchSource>());
        services.TryAddScoped<LiveVersions>();
        services.TryAddEnumerable(ServiceDescriptor.Scoped<Publishing.IPendingChanges, LiveVersions>());

        // A publication that names apps to set live makes each change through the same service, in its own transaction.
        services.TryAddScoped<Publishing.IPublicationLive>(sp => sp.GetRequiredService<LiveVersions>());
        services.AddEndpointModule<AppEndpoints>();

        // Schedules, webhooks, events and outbound webhooks (T9.4).
        Triggers.TriggersServiceCollectionExtensions.AddPrismStudioTriggers(services);
        return services;
    }
}
