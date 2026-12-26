using PrismRag.Abstractions.Hosting;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Models;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Api;
using PrismRag.Ingestion.Contracts;
using PrismRag.Ingestion.Domain;
using PrismRag.Ingestion.Infrastructure;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Application;

/// <summary>The resources of the pipelines, as the permission filter names them.</summary>
internal static class PipelineResources
{
    public const string Kind = "pipeline";

    public const string RouteValue = "pipelineId";

    public static IQueryable<IngestionPipeline> Live(this IQueryable<IngestionPipeline> pipelines) => pipelines.Where(pipeline => pipeline.DeletedAt == null);

    public static ResourceRef Reference(IngestionPipeline pipeline) => new(pipeline.WorkspaceId, Kind, pipeline.Id.ToString(), pipeline.OwnerUserId, pipeline.SharingScope);
}

/// <summary>A pipeline named by the route, with its owner and sharing scope, for the permission filter.</summary>
internal sealed class PipelineRefResolver(IngestionDbContext context) : IResourceRefResolver
{
    string IResourceRefResolver.Kind => PipelineResources.Kind;

    public async ValueTask<ResourceRef?> ResolveAsync(HttpContext httpContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(httpContext);
        if (!Guid.TryParse(httpContext.Request.RouteValues[PipelineResources.RouteValue]?.ToString(), out var id))
        {
            return null;
        }

        var found = await context.Pipelines.AsNoTracking().Live().Where(pipeline => pipeline.Id == id)
            .Select(pipeline => new { pipeline.WorkspaceId, pipeline.OwnerUserId, pipeline.SharingScope })
            .FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return found is null ? null : new ResourceRef(found.WorkspaceId, PipelineResources.Kind, id.ToString(), found.OwnerUserId, found.SharingScope);
    }
}

/// <summary>A pipeline's canvas: read, made canonical, and checked.</summary>
internal static class PipelineCanvas
{
    /// <summary>The document of canvas JSON, upgraded to the current schema; an error when it is not a pipeline's.</summary>
    public static Result<CanvasDocument> Read(string json)
    {
        CanvasDocument document;
        try
        {
            document = CanvasSerializer.Deserialize(json);
        }
        catch (CanvasFormatException failure)
        {
            return new ValidationError([new("canvas", failure.Message)], PipelineErrors.DraftInvalid);
        }

        return document.Kind == CanvasKind.Pipeline
            ? document
            : new ValidationError([new("canvas", "A pipeline's canvas is of the kind 'pipeline'.")], PipelineErrors.DraftInvalid);
    }

    /// <summary>The canvas of a new blank pipeline: the general template's.</summary>
    public static CanvasDocument Blank => BuiltInPipelines.Get("general");

    /// <summary>The models a document's nodes name: every <c>model</c> or <c>…Model</c> setting that is a model reference.</summary>
    public static IReadOnlyList<(string NodeId, string Model)> Models(CanvasDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var found = new List<(string, string)>();
        foreach (var node in document.Nodes)
        {
            Walk(node.Id, node.Config, found);
        }

        return found;
    }

    /// <summary>The checklist of a document: the validator's rules, and every model it names that the workspace cannot use.</summary>
    public static async Task<PipelineChecklistDto> ChecklistAsync(CanvasDocument document, NodeCatalog catalog, IModelResolver models, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(models);
        var items = new CanvasValidator(catalog).Validate(document)
            .Select(issue => new PipelineChecklistItemDto(issue.NodeId, issue.Severity == IssueSeverity.Error ? "error" : "warning", issue.Code, issue.Message))
            .ToList();
        foreach (var (nodeId, model) in Models(document))
        {
            if (await MissingAsync(models, model, cancellationToken).ConfigureAwait(false) is { } problem)
            {
                items.Add(new PipelineChecklistItemDto(nodeId, "error", CanvasIssueCodes.ModelMissing, problem));
            }
        }

        return new PipelineChecklistDto(items, items.Any(item => item.Severity == "error"));
    }

    /// <summary>Why a model cannot be used in the workspace, or null when it can.</summary>
    public static async Task<string?> MissingAsync(IModelResolver models, string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(models);
        if (text is not { } reference || !ModelTarget.IsValid(reference))
        {
            return $"'{text}' is not a model reference: write it as model@instance@provider.";
        }

        try
        {
            await models.DescribeAsync(reference, ModelKind.Chat, cancellationToken).ConfigureAwait(false);
            return null;
        }
        catch (ModelUnavailableException failure)
        {
            return $"The model {reference} cannot be used: {failure.Message}";
        }
    }

    private static void Walk(string nodeId, JsonElement value, List<(string, string)> found)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in value.EnumerateObject())
            {
                if ((property.Name == "model" || property.Name.EndsWith("Model", StringComparison.Ordinal)) && property.Value.ValueKind == JsonValueKind.String && property.Value.GetString() is { Length: > 0 } model)
                {
                    found.Add((nodeId, model));
                }
                else
                {
                    Walk(nodeId, property.Value, found);
                }
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in value.EnumerateArray())
            {
                Walk(nodeId, item, found);
            }
        }
    }
}

/// <summary>
/// Custom ingestion pipelines (FR-ING-030…033): created, described and shared; a draft saved whatever its checklist says,
/// validated, and published as immutable numbered versions, which datasets pin; exported and imported as a versioned JSON
/// document. Permissions are the route's; a list shows what the caller may read.
/// </summary>
internal sealed class Pipelines(IngestionDbContext context, IKnowledgeContext workspace, IKnowledgeAuthorizer permissions, NodeCatalog catalog, IModelResolver models, TimeProvider timeProvider)
{
    /// <summary>The pipelines the caller may read: their own, those shared with the workspace, and those granted to them (FR-ID-024).</summary>
    public static ValueTask<IQueryable<IngestionPipeline>> ReadableAsync(IKnowledgeAuthorizer permissions, IQueryable<IngestionPipeline> source, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(permissions);
        return permissions.FilterReadableAsync(source, PipelineResources.Kind, ids =>
        {
            var granted = ids.Select(id => Guid.TryParse(id, out var parsed) ? parsed : Guid.Empty).Where(id => id != Guid.Empty).ToList();
            return pipeline => granted.Contains(pipeline.Id);
        }, cancellationToken);
    }

    private static readonly Error _notFound = Error.NotFound(PipelineErrors.NotFound, "There is no pipeline with this id in the workspace, or you cannot see it.");

    private readonly IdFactory _ids = new(timeProvider);

    /// <summary>The custom pipelines the caller may read, or the built-in ones.</summary>
    public async Task<IReadOnlyList<PipelineDto>> ListAsync(string? kind, CancellationToken cancellationToken)
    {
        if (kind == PipelineKinds.BuiltIn)
        {
            return [.. PrismRag.Ingestion.Pipeline.BuiltInPipelineResolver.Templates.Select(template => new PipelineDto(BuiltInPipelineCatalog.Prefix + template, PipelineKinds.BuiltIn, template, null, SharingScope.Workspace.ToWireName(), null, null, null, null))];
        }

        var rows = await (await ReadableAsync(permissions, context.Pipelines.AsNoTracking().Live(), cancellationToken).ConfigureAwait(false)).OrderBy(pipeline => pipeline.Name).ThenBy(pipeline => pipeline.Id).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(Dto)];
    }

    public async Task<Result<PipelineDto>> GetAsync(Guid id, CancellationToken cancellationToken) =>
        await FindAsync(id, cancellationToken).ConfigureAwait(false) is { } pipeline ? Dto(pipeline) : _notFound;

    public async Task<Result<PipelineDto>> CreateAsync(CreatePipelineRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (workspace.Current is not { } current || workspace.User is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "A pipeline is made by a member of a workspace.");
        }

        var scope = ScopeOf(request.SharingScope);
        if (scope.IsFailure)
        {
            return scope.Error;
        }

        var document = request.Canvas is { ValueKind: not JsonValueKind.Null } canvas ? PipelineCanvas.Read(canvas.GetRawText()) : PipelineCanvas.Blank;
        if (document.IsFailure)
        {
            return document.Error;
        }

        var created = IngestionPipeline.Create(_ids.NewGuid(), current, user, request.Name, request.Description, scope.Value ?? SharingScope.Private, CanvasSerializer.Serialize(document.Value), CanvasSerializer.DefinitionHash(document.Value), timeProvider.GetUtcNow());
        if (created.IsFailure)
        {
            return created.Error;
        }

        context.Pipelines.Add(created.Value);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(created.Value);
    }

    public async Task<Result<PipelineDto>> UpdateAsync(Guid id, UpdatePipelineRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } pipeline)
        {
            return _notFound;
        }

        var scope = ScopeOf(request.SharingScope);
        if (scope.IsFailure)
        {
            return scope.Error;
        }

        var updated = pipeline.Update(request.Name, request.Description, scope.Value, timeProvider.GetUtcNow());
        if (updated.IsFailure)
        {
            return updated.Error;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(pipeline);
    }

    public async Task<Result> DeleteAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } pipeline)
        {
            return _notFound;
        }

        pipeline.Delete(timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Result.Success();
    }

    public async Task<Result<PipelineDraftDto>> GetDraftAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } pipeline)
        {
            return _notFound;
        }

        var document = CanvasSerializer.Deserialize(pipeline.Draft);
        return new PipelineDraftDto(Json(pipeline.Draft), pipeline.DraftHash, await PipelineCanvas.ChecklistAsync(document, catalog, models, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>Saves a draft: a canvas the platform reads is saved whatever its checklist says, which comes back with it.</summary>
    public async Task<Result<PipelineDraftDto>> SaveDraftAsync(Guid id, SavePipelineDraftRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } pipeline)
        {
            return _notFound;
        }

        var document = PipelineCanvas.Read(request.Canvas.GetRawText());
        if (document.IsFailure)
        {
            return document.Error;
        }

        var json = CanvasSerializer.Serialize(document.Value);
        pipeline.SaveDraft(json, CanvasSerializer.DefinitionHash(document.Value), timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new PipelineDraftDto(Json(json), pipeline.DraftHash, await PipelineCanvas.ChecklistAsync(document.Value, catalog, models, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>The checklist of the draft.</summary>
    public async Task<Result<PipelineChecklistDto>> ValidateAsync(Guid id, CancellationToken cancellationToken) =>
        await FindAsync(id, cancellationToken).ConfigureAwait(false) is { } pipeline
            ? await PipelineCanvas.ChecklistAsync(CanvasSerializer.Deserialize(pipeline.Draft), catalog, models, cancellationToken).ConfigureAwait(false)
            : _notFound;

    /// <summary>Publishes the draft as the next version; refused while its checklist has errors.</summary>
    public async Task<Result<PipelineVersionDto>> PublishAsync(Guid id, PublishPipelineRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (await FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } pipeline)
        {
            return _notFound;
        }

        if (workspace.User is not { } user)
        {
            return Error.Forbidden(PermissionErrorCodes.Forbidden, "A pipeline is published by a member of its workspace.");
        }

        var checklist = await PipelineCanvas.ChecklistAsync(CanvasSerializer.Deserialize(pipeline.Draft), catalog, models, cancellationToken).ConfigureAwait(false);
        var published = pipeline.Publish(_ids.NewGuid(), checklist.HasErrors, request.Notes, user, timeProvider.GetUtcNow());
        if (published.IsFailure)
        {
            return published.Error;
        }

        context.PipelineVersions.Add(published.Value);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Dto(published.Value);
    }

    public async Task<Result<IReadOnlyList<PipelineVersionDto>>> VersionsAsync(Guid id, CancellationToken cancellationToken)
    {
        if (await FindAsync(id, cancellationToken).ConfigureAwait(false) is null)
        {
            return _notFound;
        }

        var versions = await context.PipelineVersions.AsNoTracking().Where(version => version.PipelineId == id).OrderByDescending(version => version.Number).ToListAsync(cancellationToken).ConfigureAwait(false);
        return versions.Select(Dto).ToList();
    }

    public async Task<Result<PipelineVersionDetailDto>> VersionAsync(Guid id, int number, CancellationToken cancellationToken)
    {
        if (await FindAsync(id, cancellationToken).ConfigureAwait(false) is null)
        {
            return _notFound;
        }

        return await VersionOfAsync(id, number, cancellationToken).ConfigureAwait(false) is { } version
            ? new PipelineVersionDetailDto(Dto(version), Json(version.Definition))
            : VersionNotFound(number);
    }

    /// <summary>The pipeline as a document to import elsewhere: its draft, or the version given.</summary>
    public async Task<Result<PipelineExport>> ExportAsync(Guid id, int? number, CancellationToken cancellationToken)
    {
        if (await FindAsync(id, cancellationToken).ConfigureAwait(false) is not { } pipeline)
        {
            return _notFound;
        }

        var definition = pipeline.Draft;
        if (number is { } wanted)
        {
            if (await VersionOfAsync(id, wanted, cancellationToken).ConfigureAwait(false) is not { } version)
            {
                return VersionNotFound(wanted);
            }

            definition = version.Definition;
        }

        return ExportOf(pipeline.Name, pipeline.Description, definition);
    }

    /// <summary>The export document of a pipeline's definition, which names its models and holds no secret.</summary>
    public static PipelineExport ExportOf(string name, string? description, string definition)
    {
        var document = CanvasSerializer.Deserialize(definition);
        return new PipelineExport(PipelineExport.CurrentFormat, name, description, Json(definition), [.. PipelineCanvas.Models(document).Select(found => found.Model).Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>A new pipeline from an exported document, its canvas the draft; with the models and node types it names that the workspace does not have.</summary>
    public async Task<Result<ImportPipelineResponse>> ImportAsync(PipelineExport export, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(export);
        if (export.Format != PipelineExport.CurrentFormat)
        {
            return new ValidationError([new("format", $"The document is not a pipeline export of the format {PipelineExport.CurrentFormat}.")], PipelineErrors.ImportInvalid);
        }

        var document = PipelineCanvas.Read(export.Canvas.GetRawText());
        if (document.IsFailure)
        {
            return new ValidationError([new("canvas", document.Error.Message)], PipelineErrors.ImportInvalid);
        }

        var created = await CreateAsync(new CreatePipelineRequest(export.Name) { Description = export.Description, Canvas = export.Canvas }, cancellationToken).ConfigureAwait(false);
        if (created.IsFailure)
        {
            return created.Error;
        }

        var missing = new List<PipelineMissingResource>();
        foreach (var model in PipelineCanvas.Models(document.Value).Select(found => found.Model).Concat(export.Models).Distinct(StringComparer.Ordinal))
        {
            if (await PipelineCanvas.MissingAsync(models, model, cancellationToken).ConfigureAwait(false) is not null)
            {
                missing.Add(new PipelineMissingResource("model", model));
            }
        }

        missing.AddRange(document.Value.Nodes.Select(node => node.Type).Distinct(StringComparer.Ordinal)
            .Where(type => catalog.Find(type, CanvasKind.Pipeline) is null)
            .Select(type => new PipelineMissingResource("node", type)));
        return new ImportPipelineResponse(created.Value, missing);
    }

    /// <summary>A pipeline of the workspace the caller may see; the route's permission was checked before.</summary>
    public Task<IngestionPipeline?> FindAsync(Guid id, CancellationToken cancellationToken) =>
        context.Pipelines.Live().FirstOrDefaultAsync(pipeline => pipeline.Id == id, cancellationToken);

    /// <summary>A version of a pipeline by its number.</summary>
    public Task<IngestionPipelineVersion?> VersionOfAsync(Guid id, int number, CancellationToken cancellationToken) =>
        context.PipelineVersions.AsNoTracking().FirstOrDefaultAsync(version => version.PipelineId == id && version.Number == number, cancellationToken);

    public static Error VersionNotFound(int number) => Error.NotFound(PipelineErrors.VersionNotFound, $"The pipeline has no version {number}.");

    private static Result<SharingScope?> ScopeOf(string? text) =>
        text is null ? (SharingScope?)null : SharingScopes.Parse(text).Map(scope => (SharingScope?)scope);

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    private static PipelineDto Dto(IngestionPipeline pipeline) =>
        new(pipeline.Id.ToString(), PipelineKinds.Custom, pipeline.Name, pipeline.Description, pipeline.SharingScope.ToWireName(), pipeline.OwnerUserId, pipeline.LatestVersion, pipeline.CreatedAt, pipeline.UpdatedAt);

    private static PipelineVersionDto Dto(IngestionPipelineVersion version) =>
        new(version.Id, version.PipelineId, version.Number, version.Notes, version.DefinitionHash, version.PublishedBy, version.PublishedAt);
}

/// <summary>
/// The versions a dataset may pin (FR-DS-006, FR-ING-033), for the Knowledge module: a version of a pipeline of the
/// current workspace that is not deleted and that the caller may read.
/// </summary>
internal sealed class PipelineVersionDirectory(IngestionDbContext context, IKnowledgeAuthorizer permissions) : IPipelineVersionDirectory
{
    public async Task<bool> SelectableAsync(Guid versionId, CancellationToken cancellationToken)
    {
        var pipeline = await context.PipelineVersions.AsNoTracking().Where(version => version.Id == versionId).Select(version => (Guid?)version.PipelineId).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return pipeline is { } id && await (await Pipelines.ReadableAsync(permissions, context.Pipelines.AsNoTracking().Live(), cancellationToken).ConfigureAwait(false)).AnyAsync(candidate => candidate.Id == id, cancellationToken).ConfigureAwait(false);
    }
}
