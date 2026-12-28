using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Compilation.Application;
using PrismRag.Compilation.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;
using PageRequest = PrismRag.Infrastructure.Api.PageRequest;

namespace PrismRag.Compilation.Endpoints;

/// <summary>
/// The Compilation module's routes (FR-KC-001…003, 024): template groups, the built-in templates, a dataset's compilation
/// status and its regeneration. Every member reads the groups they can see; editors and above create; a group is changed
/// by its owner, or by editors and above when it is shared. A key reads with <c>datasets:read</c> and writes with
/// <c>datasets:write</c>.
/// </summary>
internal sealed class CompilationEndpointModule : IEndpointModule
{
    /// <summary>The scope a key needs to read template groups and the status of a dataset.</summary>
    public const string ReadScope = "datasets:read";

    /// <summary>The scope a key needs to change template groups and regenerate a dataset's artifacts.</summary>
    public const string WriteScope = "datasets:write";

    private const string Kind = CompilationResources.TemplateGroup;

    private const string RouteValue = CompilationResources.TemplateGroupRouteValue;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var groups = endpoints.MapApiGroup("compilation-template-groups", "Compilation").Protected();
        groups.MapGet("/", ListAsync).WithName("ListCompilationTemplateGroups").Produces<IReadOnlyList<TemplateGroupDto>>().RequirePermission(Permission.Read, ReadScope);
        groups.MapPost("/", CreateAsync).WithName("CreateCompilationTemplateGroup").Produces<TemplateGroupDto>(StatusCodes.Status201Created)
            .RequirePermission(Permission.Create, WriteScope).Audited("compilation.template_group_create");
        groups.MapGet("/{groupId}", GetAsync).WithName("GetCompilationTemplateGroup").Produces<TemplateGroupDto>().RequirePermission(Permission.Read, ReadScope, Kind);
        groups.MapPut("/{groupId}", UpdateAsync).WithName("UpdateCompilationTemplateGroup").Produces<TemplateGroupDto>()
            .RequirePermission(Permission.Edit, WriteScope, Kind).Audited("compilation.template_group_update", Kind, RouteValue);
        groups.MapDelete("/{groupId}", DeleteAsync).WithName("DeleteCompilationTemplateGroup").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Delete, WriteScope, Kind).Audited("compilation.template_group_delete", Kind, RouteValue);

        var templates = endpoints.MapApiGroup("compilation-templates", "Compilation").Protected();
        templates.MapGet("/builtins", BuiltinsAsync).WithName("ListBuiltinCompilationTemplates").Produces<IReadOnlyList<BuiltinTemplateDto>>().RequirePermission(Permission.Read, ReadScope);

        var datasets = endpoints.MapApiGroup("datasets", "Compilation").Protected();
        datasets.MapGet("/{datasetId}/compilation/status", StatusAsync).WithName("GetCompilationStatus").Produces<CompilationStatusDto>()
            .RequirePermission(Permission.Read, ReadScope, KnowledgeResources.Dataset);
        datasets.MapPost("/{datasetId}/artifacts:regenerate", RegenerateAsync).WithName("RegenerateArtifacts").Produces<RegenerateArtifactsResponse>(StatusCodes.Status202Accepted)
            .RequirePermission(Permission.Edit, WriteScope, KnowledgeResources.Dataset).Audited("compilation.regenerate", KnowledgeResources.Dataset, KnowledgeResources.DatasetRouteValue);

        // The artifacts (FR-KC-022, FR-KC-023): read by whoever reads the dataset, edited and deleted by whoever edits it.
        datasets.MapGet("/{datasetId}/artifacts", ListArtifactsAsync).WithName("ListArtifacts").Produces<Page<ArtifactDto>>()
            .RequirePermission(Permission.Read, ReadScope, KnowledgeResources.Dataset);
        datasets.MapGet("/{datasetId}/graph/entities", EntitiesAsync).WithName("ListGraphEntities").WithSummary("The entities of the dataset's graph that a query names, as the caller may see them.")
            .Produces<IReadOnlyList<GraphEntity>>().RequirePermission(Permission.Read, ReadScope, KnowledgeResources.Dataset);
        datasets.MapGet("/{datasetId}/graph/neighbours", NeighboursAsync).WithName("ListGraphNeighbours").WithSummary("The relations from and to the entity of the key, to a depth of 1 or 2, between entities the caller may see.")
            .Produces<IReadOnlyList<GraphRelation>>().RequirePermission(Permission.Read, ReadScope, KnowledgeResources.Dataset);
        datasets.MapGet("/{datasetId}/graph/communities", CommunitiesAsync).WithName("ListGraphCommunities").WithSummary("The communities of the dataset's graph at a level, the most highly rated first, that rest only on documents the caller may read.")
            .Produces<IReadOnlyList<GraphCommunity>>().RequirePermission(Permission.Read, ReadScope, KnowledgeResources.Dataset);
        datasets.MapGet("/{datasetId}/graph/community", CommunityAsync).WithName("GetGraphCommunity").WithSummary("A community of the dataset's graph by its key, with its report, members, parent and children.")
            .Produces<GraphCommunity>().ProducesProblem(StatusCodes.Status404NotFound).RequirePermission(Permission.Read, ReadScope, KnowledgeResources.Dataset);
        datasets.MapGet("/{datasetId}/artifacts/graph", GraphAsync).WithName("GetArtifactGraph").Produces<ArtifactGraphDto>()
            .RequirePermission(Permission.Read, ReadScope, KnowledgeResources.Dataset);
        datasets.MapGet("/{datasetId}/artifacts/{artifactId:guid}", GetArtifactAsync).WithName("GetArtifact").Produces<ArtifactDetailDto>()
            .RequirePermission(Permission.Read, ReadScope, KnowledgeResources.Dataset);
        datasets.MapPut("/{datasetId}/artifacts/{artifactId:guid}", UpdateArtifactAsync).WithName("UpdateArtifact").Produces<ArtifactDetailDto>()
            .RequirePermission(Permission.Edit, WriteScope, KnowledgeResources.Dataset).Audited("compilation.artifact_update", KnowledgeResources.Dataset, KnowledgeResources.DatasetRouteValue);
        datasets.MapDelete("/{datasetId}/artifacts/{artifactId:guid}", DeleteArtifactAsync).WithName("DeleteArtifact").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Edit, WriteScope, KnowledgeResources.Dataset).Audited("compilation.artifact_delete", KnowledgeResources.Dataset, KnowledgeResources.DatasetRouteValue);
        datasets.MapGet("/{datasetId}/navigation", NavigationAsync).WithName("GetNavigation").Produces<IReadOnlyList<NavigationNodeDto>>()
            .RequirePermission(Permission.Read, ReadScope, KnowledgeResources.Dataset);
        datasets.MapGet("/{datasetId}/navigation/{nodeId:guid}/children", NavigationChildrenAsync).WithName("GetNavigationChildren").Produces<IReadOnlyList<NavigationNodeDto>>()
            .RequirePermission(Permission.Read, ReadScope, KnowledgeResources.Dataset);
        datasets.MapGet("/{datasetId}/skills", SkillsAsync).WithName("ListDatasetSkills").Produces<IReadOnlyList<NavigationNodeDto>>()
            .RequirePermission(Permission.Read, ReadScope, KnowledgeResources.Dataset);
        datasets.MapGet("/{datasetId}/documents/{documentId}/structure", StructureAsync).WithName("GetDocumentStructure").Produces<DocumentStructureDto>()
            .RequirePermission(Permission.Read, ReadScope, KnowledgeResources.Dataset);
        datasets.MapGet("/{datasetId}/documents/{documentId}/claims", ClaimsAsync).WithName("ListDocumentClaims").Produces<IReadOnlyList<ClaimDto>>()
            .RequirePermission(Permission.Read, ReadScope, KnowledgeResources.Dataset);
    }

    private static async Task<IResult> ListArtifactsAsync(string datasetId, PageRequest page, string? kind, string? document, Artifacts artifacts, HttpContext context)
    {
        DocumentId? named = null;
        if (document is not null)
        {
            if (!DocumentId.TryParse(document, out var parsed))
            {
                return new SharedKernel.ValidationError("document", "The document is a document id.").ToProblem();
            }

            named = parsed;
        }

        return (await artifacts.ListAsync(DatasetId.Parse(datasetId), kind, named, page, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();
    }

    private static async Task<IResult> GetArtifactAsync(string datasetId, Guid artifactId, Artifacts artifacts, HttpContext context) =>
        (await artifacts.GetAsync(DatasetId.Parse(datasetId), artifactId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> UpdateArtifactAsync(string datasetId, Guid artifactId, UpdateArtifactRequest request, Artifacts artifacts, HttpContext context) =>
        (await artifacts.UpdateAsync(DatasetId.Parse(datasetId), artifactId, request, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteArtifactAsync(string datasetId, Guid artifactId, Artifacts artifacts, HttpContext context)
    {
        var result = await artifacts.DeleteAsync(DatasetId.Parse(datasetId), artifactId, context.RequestAborted).ConfigureAwait(false);
        return result.IsSuccess ? Results.NoContent() : result.Error.ToProblem();
    }

    private static async Task<IResult> EntitiesAsync(string datasetId, string? q, int? limit, INavigationService navigation, HttpContext context) =>
        Results.Ok(await navigation.EntitiesAsync([DatasetId.Parse(datasetId)], q, null, limit ?? 50, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> NeighboursAsync(string datasetId, string key, int? depth, int? limit, INavigationService navigation, HttpContext context) =>
        Results.Ok(await navigation.RelationsAsync(DatasetId.Parse(datasetId), key, depth ?? 1, limit ?? 50, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> CommunitiesAsync(string datasetId, int? level, int? limit, INavigationService navigation, HttpContext context) =>
        Results.Ok(await navigation.CommunitiesAsync([DatasetId.Parse(datasetId)], level, limit ?? 50, context.RequestAborted).ConfigureAwait(false));

    private static async Task<IResult> CommunityAsync(string datasetId, string key, INavigationService navigation, HttpContext context) =>
        await navigation.CommunityAsync(DatasetId.Parse(datasetId), key, context.RequestAborted).ConfigureAwait(false) is { } community
            ? Results.Ok(community)
            : Results.Problem(statusCode: StatusCodes.Status404NotFound, title: "No such community", detail: "The dataset's graph has no community of this key that you may see.");

    private static async Task<IResult> GraphAsync(string datasetId, Artifacts artifacts, HttpContext context) =>
        (await artifacts.GraphAsync(DatasetId.Parse(datasetId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> NavigationAsync(string datasetId, Artifacts artifacts, HttpContext context) =>
        (await artifacts.NavigationAsync(DatasetId.Parse(datasetId), null, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> NavigationChildrenAsync(string datasetId, Guid nodeId, Artifacts artifacts, HttpContext context) =>
        (await artifacts.NavigationAsync(DatasetId.Parse(datasetId), nodeId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> SkillsAsync(string datasetId, Artifacts artifacts, HttpContext context) =>
        (await artifacts.SkillsAsync(DatasetId.Parse(datasetId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> StructureAsync(string datasetId, string documentId, Artifacts artifacts, HttpContext context) =>
        DocumentId.TryParse(documentId, out var document)
            ? (await artifacts.StructureAsync(DatasetId.Parse(datasetId), document, context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : Results.NotFound();

    private static async Task<IResult> ClaimsAsync(string datasetId, string documentId, string? query, Artifacts artifacts, HttpContext context) =>
        DocumentId.TryParse(documentId, out var document)
            ? (await artifacts.ClaimsAsync(DatasetId.Parse(datasetId), document, query, context.RequestAborted).ConfigureAwait(false)).ToHttpResult()
            : Results.NotFound();

    private static Guid Group(string groupId) => Guid.Parse(groupId);

    private static async Task<IResult> ListAsync(IDispatcher dispatcher, HttpContext context) =>
        (await dispatcher.QueryAsync(new ListTemplateGroupsQuery(), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> CreateAsync(TemplateGroupRequest request, IDispatcher dispatcher, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new CreateTemplateGroupCommand(request), context.RequestAborted).ConfigureAwait(false);
        return result.Match(group => Results.Created(new Uri($"/rag/v1/compilation-template-groups/{group.Id}", UriKind.Relative), group), error => error.ToProblem());
    }

    private static async Task<IResult> GetAsync(string groupId, IDispatcher dispatcher, HttpContext context) =>
        (await dispatcher.QueryAsync(new GetTemplateGroupQuery(Group(groupId)), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> UpdateAsync(string groupId, TemplateGroupRequest request, IDispatcher dispatcher, HttpContext context) =>
        (await dispatcher.SendAsync(new UpdateTemplateGroupCommand(Group(groupId), request), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteAsync(string groupId, IDispatcher dispatcher, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new DeleteTemplateGroupCommand(Group(groupId)), context.RequestAborted).ConfigureAwait(false);
        return result.Match(_ => Results.NoContent(), error => error.ToProblem());
    }

    private static async Task<IResult> BuiltinsAsync(IDispatcher dispatcher, HttpContext context) =>
        (await dispatcher.QueryAsync(new BuiltinTemplatesQuery(), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> StatusAsync(string datasetId, IDispatcher dispatcher, HttpContext context) =>
        (await dispatcher.QueryAsync(new CompilationStatusQuery(DatasetId.Parse(datasetId)), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> RegenerateAsync(string datasetId, RegenerateArtifactsRequest request, IDispatcher dispatcher, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new RegenerateArtifactsCommand(DatasetId.Parse(datasetId), request), context.RequestAborted).ConfigureAwait(false);
        return result.Match(accepted => Results.Accepted(value: accepted), error => error.ToProblem());
    }
}
