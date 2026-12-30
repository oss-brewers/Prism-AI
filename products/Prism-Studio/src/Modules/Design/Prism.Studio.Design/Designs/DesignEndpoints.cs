using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Kernel.Paging;

using Prism.Studio.Stores.PostgreSql;
namespace Prism.Studio.Design.Designs;

/// <summary>The routes of solutions, designs and drafts (T5.6; L09, sections 2.1, 2.2 and 5).</summary>
public sealed class DesignEndpoints : IEndpointModule
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var solutions = endpoints.MapWorkspaceGroup("solutions", "Design");
        solutions.MapGet("/", async (SolutionService service, string? cursor, int? limit, CancellationToken ct) => (await service.ListSolutionsAsync(cursor, Math.Clamp(limit ?? 50, 1, 200), ct)).ToHttpResult())
            .WithName("ListSolutions").WithSummary("The solutions the caller may read, by slug.").Produces<Page<SolutionView>>();
        solutions.MapPost("/", async (SolutionService service, [FromBody] SolutionBody? body, CancellationToken ct) => Created(await service.CreateSolutionAsync(body, ct)))
            .WithName("CreateSolution").WithSummary("Creates a solution, owned by the caller.").Produces<SolutionView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
        solutions.MapGet("/{solution}", async (SolutionService service, string solution, CancellationToken ct) => (await service.GetSolutionAsync(solution, ct)).ToHttpResult())
            .WithName("GetSolution").WithSummary("A solution.").Produces<SolutionView>().ProducesProblem(StatusCodes.Status404NotFound);
        solutions.MapPatch("/{solution}", async (SolutionService service, string solution, [FromBody] RenameBody? body, CancellationToken ct) => (await service.RenameSolutionAsync(solution, body, ct)).ToHttpResult())
            .WithName("RenameSolution").WithSummary("Renames a solution, or changes its description.").Produces<SolutionView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound);
        solutions.MapDelete("/{solution}", async (SolutionService service, string solution, CancellationToken ct) => NoContent(await service.DeleteSolutionAsync(solution, ct)))
            .WithName("DeleteSolution").WithSummary("Deletes a solution and its designs.").Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);

        solutions.MapGet("/{solution}/designs", async (SolutionService service, string solution, string? cursor, int? limit, CancellationToken ct) => (await service.ListDesignsAsync(solution, ct)).ToHttpResult())
            .WithName("ListDesigns").WithSummary("The designs of a solution the caller may read.").Produces<Page<DesignView>>().ProducesProblem(StatusCodes.Status404NotFound);
        solutions.MapPost("/{solution}/designs", async (SolutionService service, string solution, [FromBody] DesignBody? body, CancellationToken ct) => Created(await service.CreateDesignAsync(solution, body, ct)))
            .WithName("CreateDesign").WithSummary("Creates a design of a kind, with the empty document of its kind as its draft.").Produces<DesignView>(StatusCodes.Status201Created).ProducesProblem(StatusCodes.Status400BadRequest);
        solutions.MapGet("/{solution}/designs/{design}", async (SolutionService service, string solution, string design, CancellationToken ct) => (await service.GetDesignAsync(solution, design, ct)).ToHttpResult())
            .WithName("GetDesign").WithSummary("A design.").Produces<DesignView>().ProducesProblem(StatusCodes.Status404NotFound);
        solutions.MapPatch("/{solution}/designs/{design}", async (SolutionService service, string solution, string design, [FromBody] RenameBody? body, CancellationToken ct) => (await service.RenameDesignAsync(solution, design, body, ct)).ToHttpResult())
            .WithName("RenameDesign").WithSummary("Renames a design, or changes its description.").Produces<DesignView>().ProducesProblem(StatusCodes.Status400BadRequest);
        solutions.MapDelete("/{solution}/designs/{design}", async (SolutionService service, string solution, string design, CancellationToken ct) => NoContent(await service.DeleteDesignAsync(solution, design, ct)))
            .WithName("DeleteDesign").WithSummary("Deletes a design.").Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status404NotFound);

        solutions.MapGet("/{solution}/designs/{design}/draft", async (DraftService drafts, string solution, string design, CancellationToken ct) => (await drafts.GetAsync(solution, design, ct)).ToHttpResult())
            .WithName("GetDraft").WithSummary("A design's draft, with its lock and the server's last findings for its hash.").Produces<DraftView>().ProducesProblem(StatusCodes.Status404NotFound);
        solutions.MapPut("/{solution}/designs/{design}/draft", SaveAsync)
            .WithName("SaveDraft").WithSummary("Saves a draft against the hash it was based on; a conflict answers the current draft.")
            .Produces<DraftSavedView>().ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status422UnprocessableEntity).ProducesProblem(StatusCodes.Status423Locked);
        solutions.MapPost("/{solution}/designs/{design}/draft:validate", async (DraftService drafts, string solution, string design, [FromBody] ValidateBody? body, CancellationToken ct) => (await drafts.ValidateAsync(solution, design, body, ct)).ToHttpResult())
            .WithName("ValidateDraft").WithSummary("Validates the saved draft (passes 1 to 6), keeping the findings for its hash, or a document sent, without saving it.").Produces<ValidationResultView>().ProducesProblem(StatusCodes.Status409Conflict);
        solutions.MapPost("/{solution}/designs/{design}/draft:sample", SampleAsync)
            .WithName("SampleDraft").WithSummary("For a context layer: its draft over one document, the form's file, each stage's result in order (the sample pane).")
            .Accepts<DraftSampleForm>("multipart/form-data")
            .Produces<DraftSampleView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status413PayloadTooLarge).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        solutions.MapPost("/{solution}/designs/{design}/draft:try-retrieval", async (ContextTrials trials, string solution, string design, [FromBody] TryRetrievalBody? body, CancellationToken ct) =>
                (await trials.TryRetrievalAsync(solution, design, body, ct)).ToHttpResult())
            .WithName("TryDraftRetrieval").WithSummary("For a context layer: a question through the draft's retrieval template, or two side by side, with what each step did.")
            .Produces<RetrievalTrialsView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status503ServiceUnavailable);
        solutions.MapPost("/{solution}/designs/{design}/draft:lock", async (DraftService drafts, string solution, string design, [FromBody] LockBody? body, CancellationToken ct) => (await drafts.LockAsync(solution, design, body, ct)).ToHttpResult())
            .WithName("LockDraft").WithSummary("Takes or renews the draft's lock; an administrator may take it over.").Produces<DraftLockView>().ProducesProblem(StatusCodes.Status423Locked);
        solutions.MapPost("/{solution}/designs/{design}/draft:unlock", async (DraftService drafts, string solution, string design, CancellationToken ct) => NoContent(await drafts.UnlockAsync(solution, design, ct)))
            .WithName("UnlockDraft").WithSummary("Releases the draft's lock.").Produces(StatusCodes.Status204NoContent).ProducesProblem(StatusCodes.Status423Locked);
        solutions.MapGet("/{solution}/designs/{design}/draft/history", async (DraftService drafts, string solution, string design, int? limit, CancellationToken ct) => (await drafts.HistoryAsync(solution, design, limit ?? 50, ct)).ToHttpResult())
            .WithName("DraftHistory").WithSummary("The draft's history: a save a minute, for 30 days.").Produces<Page<DraftHistoryView>>();
        solutions.MapGet("/{solution}/designs/{design}/draft/history/{revision:long}", async (DraftService drafts, string solution, string design, long revision, CancellationToken ct) =>
                (await drafts.HistoryEntryAsync(solution, design, revision, ct)).ToHttpResult())
            .WithName("GetDraftHistoryEntry").WithSummary("One save of the draft's history, with its document, to open, compare with the draft and restore.")
            .Produces<DraftHistoryEntryView>().ProducesProblem(StatusCodes.Status404NotFound);
        solutions.MapGet("/{solution}/designs/{design}/draft/events", EventsAsync)
            .WithName("DraftEvents").WithSummary("The draft's saves and locks, as server-sent events, for a person who has the canvas open read-only.").Produces(StatusCodes.Status200OK, contentType: "text/event-stream");

        // The version panel (T6.5).
        solutions.MapGet("/{solution}/designs/{design}/versions", async (VersionService versions, string solution, string design, string? cursor, int? limit, CancellationToken ct) =>
                (await versions.ListAsync(solution, design, cursor, Math.Clamp(limit ?? 50, 1, 200), ct)).ToHttpResult())
            .WithName("ListDesignVersions").WithSummary("The versions of a design, newest first.").Produces<Page<DesignVersionView>>().ProducesProblem(StatusCodes.Status404NotFound);
        solutions.MapGet("/{solution}/designs/{design}/versions/{number:int}", async (VersionService versions, string solution, string design, int number, CancellationToken ct) =>
                (await versions.GetAsync(solution, design, number, ct)).ToHttpResult())
            .WithName("GetDesignVersion").WithSummary("A version of a design, with its document.").Produces<DesignVersionView>().ProducesProblem(StatusCodes.Status404NotFound);
        solutions.MapGet("/{solution}/designs/{design}/versions/{number:int}/diff", async (VersionService versions, string solution, string design, int number, string? against, CancellationToken ct) =>
                (await versions.DiffAsync(solution, design, number, against, ct)).ToHttpResult())
            .WithName("DiffDesignVersion").WithSummary("What changed from a version to another version or to the draft.").Produces<VersionDiffView>().ProducesProblem(StatusCodes.Status404NotFound);
        solutions.MapPost("/{solution}/designs/{design}/versions/{number:int}:restore", RestoreAsync)
            .WithName("RestoreDesignVersion").WithSummary("Makes a version's document the draft, against the draft's hash.").Produces<DraftSavedView>()
            .ProducesProblem(StatusCodes.Status404NotFound).ProducesProblem(StatusCodes.Status409Conflict).ProducesProblem(StatusCodes.Status423Locked);

        // A solution's releases (T13.4), beside the Publishing module's POST …/releases that makes them.
        var releases = endpoints.MapWorkspaceGroup("solutions", "Publishing");
        releases.MapGet("/{solution}/releases", async (VersionService versions, string solution, string? cursor, int? limit, CancellationToken ct) =>
                (await versions.ReleasesAsync(solution, cursor, Math.Clamp(limit ?? 50, 1, 200), ct)).ToHttpResult())
            .WithName("ListReleases").WithSummary("The releases of a solution, newest first, each with the designs it published and the version it gave each.")
            .Produces<Page<SolutionReleaseView>>().ProducesProblem(StatusCodes.Status404NotFound);
    }

    // The sample: the form's file, within the size the client allows, and the node of the route to try, when the form names one.
    private static async Task<IResult> SampleAsync(ContextTrials trials, string solution, string design, HttpRequest request, CancellationToken ct)
    {
        if (!trials.Installed)
        {
            return ContextTrials.NotInstalled.ToProblem();
        }

        if (request.ContentLength > ContextTrials.MaxSampleBytes)
        {
            return new Error("studio.validation", $"A sample is at most {ContextTrials.MaxSampleBytes} bytes.", ErrorKind.TooLarge).ToProblem();
        }

        if (request.HttpContext.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } size)
        {
            size.MaxRequestBodySize = ContextTrials.MaxSampleBytes + (64 * 1024);
        }

        if (!request.HasFormContentType || await request.ReadFormAsync(ct) is not { } form || form.Files.GetFile("file") is not { } file)
        {
            return new Error("studio.validation", "Send the sample as multipart/form-data, in the part file.", ErrorKind.Validation)
            {
                Fields = [new FieldError("file", "required", "Send the sample as multipart/form-data, in the part file.")],
            }.ToProblem();
        }

        if (file.Length > ContextTrials.MaxSampleBytes)
        {
            return new Error("studio.validation", $"A sample is at most {ContextTrials.MaxSampleBytes} bytes.", ErrorKind.TooLarge).ToProblem();
        }

        using var buffer = new MemoryStream((int)file.Length);
        await using (var content = file.OpenReadStream())
        {
            await content.CopyToAsync(buffer, ct);
        }

        var node = form.TryGetValue("node", out var named) ? named.ToString() : request.Query["node"].ToString();
        return (await trials.SampleAsync(solution, design, file.FileName, file.ContentType, buffer.GetBuffer().AsMemory(0, (int)buffer.Length), node.Length == 0 ? null : node, ct))
            .ToHttpResult();
    }

    private static async Task<IResult> RestoreAsync(VersionService versions, string solution, string design, int number, [FromBody] RestoreBody? body, CancellationToken ct) =>
        Saved(await versions.RestoreAsync(solution, design, number, body, ct));

    private static async Task<IResult> SaveAsync(DraftService drafts, string solution, string design, [FromBody] DraftBody? body, HttpContext http, CancellationToken ct) =>
        Saved(await drafts.SaveAsync(solution, design, body, ct));

    private static IResult Saved(SaveOutcome outcome)
    {
        if (outcome.Saved is { } saved)
        {
            return Results.Ok(saved);
        }

        if (outcome.Current is { } current)
        {
            var problem = ProblemMapping.ToProblemDetails(outcome.Error!);
            problem.Extensions["current"] = current;
            return Results.Json(problem, Web, "application/problem+json", problem.Status);
        }

        return outcome.Error!.ToProblem();
    }

    private static async Task EventsAsync(DraftService drafts, DraftEvents events, string solution, string design, HttpContext http, CancellationToken ct)
    {
        var found = await drafts.StreamableAsync(solution, design, ct);
        if (!found.IsSuccess)
        {
            await found.Error.ToProblem().ExecuteAsync(http);
            return;
        }

        var response = http.Response;
        response.ContentType = "text/event-stream";
        response.Headers.CacheControl = "no-cache, no-transform";
        response.Headers["X-Accel-Buffering"] = "no";
        http.Features.Get<IHttpResponseBodyFeature>()?.DisableBuffering();
        var (reader, subscription) = events.Subscribe(found.Value);
        using (subscription)
        {
            await response.WriteAsync(": open\n\n", ct);
            await response.Body.FlushAsync(ct);
            try
            {
                while (await reader.WaitToReadAsync(ct))
                {
                    while (reader.TryRead(out var item))
                    {
                        await response.WriteAsync($"event: {item.Type}\ndata: {JsonSerializer.Serialize(item.Data, Web)}\n\n", ct);
                        await response.Body.FlushAsync(ct);
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                // The person closed the canvas.
            }
        }
    }

    private static IResult Created<T>(Result<T> result) => result.IsSuccess ? Results.Json(result.Value, Web, statusCode: StatusCodes.Status201Created) : result.Error.ToProblem();

    private static IResult NoContent(Result<bool> result) => result.IsSuccess ? Results.NoContent() : result.Error.ToProblem();
}

/// <summary>The form of <c>POST …/draft:sample</c>: the sample as <c>file</c>, and the node of the route to try it on as <c>node</c>, when not the
/// route its media type takes.</summary>
/// <param name="File">The sample.</param>
/// <param name="Node">A route, one of its stages, or a dataset without routes.</param>
public sealed record DraftSampleForm(IFormFile File, string? Node);

/// <summary>Registers the Design module.</summary>
public static class DesignServiceCollectionExtensions
{
    /// <summary>Adds the Design module's services and routes: solutions, designs and drafts (T5.6).</summary>
    public static IServiceCollection AddPrismStudioDesign(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddScoped<SolutionService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Workspaces.IResourceDirectory, DesignResourceDirectory>());

        // The module's part of the search of a workspace (L10, section 8).
        services.TryAddEnumerable(ServiceDescriptor.Scoped<Workspaces.IWorkspaceSearchSource, DesignSearchSource>());
        services.TryAddScoped<DraftService>();
        services.TryAddScoped<VersionService>();
        services.TryAddScoped<ContextTrials>();
        services.TryAddScoped<IDesignReader, DesignReader>();
        services.TryAddScoped<DesignDrafts>();
        services.TryAddScoped<IDesignDrafts>(sp => sp.GetRequiredService<DesignDrafts>());
        services.TryAddSingleton<IDesignVersions, DesignVersionEntries>();
        services.TryAddSingleton(sp => new DraftEvents(sp.GetService<StudioDataSource>()));
        services.TryAddSingleton(sp => new DraftEventListener(sp.GetRequiredService<DraftEvents>(), sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<DraftEventListener>>(),
            sp.GetService<TimeProvider>() ?? TimeProvider.System, sp.GetService<StudioDataSource>()));
        services.AddHostedService(sp => sp.GetRequiredService<DraftEventListener>());
        services.AddEndpointModule<DesignEndpoints>();
        services.TryAddScoped<Packages.SolutionPackages>();
        services.AddEndpointModule<Packages.PackageEndpoints>();
        // The gallery (T12.2): Studio's templates, an operator's files and the workspace's own; extension packages add their sources.
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Extensions.ISolutionTemplateSource>(Gallery.BuiltInTemplates.Instance));
        services.TryAddSingleton<Gallery.GalleryOptions>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Extensions.ISolutionTemplateSource, Gallery.FileTemplates>());
        services.TryAddSingleton<Gallery.GalleryCatalog>();
        services.TryAddScoped<Gallery.GalleryService>();
        services.AddEndpointModule<Gallery.GalleryEndpoints>();
        services.TryAddScoped<WorkflowExports>();
        services.AddEndpointModule<WorkflowExportEndpoints>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Workspaces.IRetentionParticipant, DesignRetention>());
        return services;
    }
}
