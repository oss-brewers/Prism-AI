using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Compilation.Application;
using PrismRag.Compilation.Contracts;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel.Ids;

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
    }

    private static Guid Group(string groupId) => Guid.Parse(groupId);

    private static async Task<IResult> ListAsync(IDispatcher dispatcher, HttpContext context) =>
        (await dispatcher.QueryAsync(new ListTemplateGroupsQuery(), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> CreateAsync(TemplateGroupRequest request, IDispatcher dispatcher, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new CreateTemplateGroupCommand(request), context.RequestAborted).ConfigureAwait(false);
        return result.Match(group => Results.Created(new Uri($"/api/v1/compilation-template-groups/{group.Id}", UriKind.Relative), group), error => error.ToProblem());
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
