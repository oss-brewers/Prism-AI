using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using PrismRag.Agents.Application;
using PrismRag.Agents.Contracts;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PageRequest = PrismRag.Infrastructure.Api.PageRequest;

namespace PrismRag.Agents.Endpoints;

/// <summary>
/// The Agents module's routes (FR-AGT-002…007): agents, their drafts, versions, export and import, the templates, and the
/// catalogues of node types and tools. Every member lists and reads the agents they can see; editors and above create;
/// an agent is changed by its owner, or by editors and above when it is shared; it is deleted, or its sharing changed,
/// by its owner or the workspace's owners and admins. A change of the agent or of its draft carries the <c>If-Match</c>
/// of the version it was made from. A key reads with <c>agents:run</c> and authors with <c>admin</c>.
/// </summary>
internal sealed class AgentsEndpointModule : IEndpointModule
{
    /// <summary>The scope a key needs to read agents and the catalogues.</summary>
    public const string ReadScope = "agents:run";

    /// <summary>The scope a key needs to author agents.</summary>
    public const string WriteScope = "admin";

    private const string Kind = AgentsResources.Agent;

    private const string RouteValue = AgentsResources.AgentRouteValue;

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var agents = endpoints.MapApiGroup("agents", "Agents").Protected();
        agents.MapGet("/", ListAsync).WithName("ListAgents").Produces<Page<AgentDto>>().RequirePermission(Permission.Read, ReadScope);
        agents.MapPost("/", CreateAsync).WithName("CreateAgent").Produces<AgentDto>(StatusCodes.Status201Created).RequirePermission(Permission.Create, WriteScope);
        agents.MapGet("/templates", TemplatesAsync).WithName("ListAgentTemplates").Produces<IReadOnlyList<AgentTemplateDto>>().RequirePermission(Permission.Read, ReadScope);
        agents.MapGet("/{agentId}", GetAsync).WithName("GetAgent").Produces<AgentDto>().RequirePermission(Permission.Read, ReadScope, Kind);
        // The permission comes before the entity tag, so that a caller who may not see the agent learns nothing of it.
        agents.MapPatch("/{agentId}", UpdateAsync).WithName("UpdateAgent").Produces<AgentDto>()
            .RequirePermission(Permission.Edit, WriteScope, Kind).RequireIfMatch().Audited("agent.update", Kind, RouteValue);
        agents.MapDelete("/{agentId}", DeleteAsync).WithName("DeleteAgent").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Delete, WriteScope, Kind).Audited("agent.delete", Kind, RouteValue);
        agents.MapPut("/{agentId}/tags", SetTagsAsync).WithName("SetAgentTags").Produces<AgentDto>().RequirePermission(Permission.Edit, WriteScope, Kind);

        // The draft (FR-AGT-004): saved whole, as often as the canvas likes, with the checklist in the answer.
        agents.MapGet("/{agentId}/draft", GetDraftAsync).WithName("GetAgentDraft").Produces<AgentDraftDto>().RequirePermission(Permission.Read, ReadScope, Kind);
        agents.MapPut("/{agentId}/draft", SaveDraftAsync).WithName("SaveAgentDraft").Produces<AgentDraftDto>()
            .RequirePermission(Permission.Edit, WriteScope, Kind).RequireIfMatch();
        agents.MapPost("/{agentId}:validate", ValidateAsync).WithName("ValidateAgent").Produces<ChecklistDto>().RequirePermission(Permission.Read, ReadScope, Kind);
        agents.MapPost("/{agentId}:publish", PublishAsync).WithName("PublishAgent").Produces<AgentVersionDto>(StatusCodes.Status201Created)
            .RequirePermission(Permission.Edit, WriteScope, Kind).Audited("agent.publish", Kind, RouteValue);

        // The versions: immutable but for their names; the published one is not deleted.
        agents.MapGet("/{agentId}/versions", ListVersionsAsync).WithName("ListAgentVersions").Produces<IReadOnlyList<AgentVersionDto>>().RequirePermission(Permission.Read, ReadScope, Kind);
        agents.MapGet("/{agentId}/versions/{number:int}", GetVersionAsync).WithName("GetAgentVersion").Produces<AgentVersionDto>().RequirePermission(Permission.Read, ReadScope, Kind);
        agents.MapPatch("/{agentId}/versions/{number:int}", RenameVersionAsync).WithName("RenameAgentVersion").Produces<AgentVersionDto>().RequirePermission(Permission.Edit, WriteScope, Kind);
        agents.MapPost("/{agentId}/versions/{number:int}:restore", RestoreVersionAsync).WithName("RestoreAgentVersion").Produces<AgentDraftDto>()
            .RequirePermission(Permission.Edit, WriteScope, Kind).Audited("agent.restore", Kind, RouteValue);
        agents.MapDelete("/{agentId}/versions/{number:int}", DeleteVersionAsync).WithName("DeleteAgentVersion").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Edit, WriteScope, Kind).Audited("agent.version_delete", Kind, RouteValue);

        // Export and import (FR-AGT-005).
        agents.MapGet("/{agentId}:export", ExportAsync).WithName("ExportAgent").Produces<AgentExport>().RequirePermission(Permission.Read, ReadScope, Kind);
        var import = endpoints.MapApiGroup("agents:import", "Agents").Protected();
        import.MapPost("/", ImportAsync).WithName("ImportAgent").Produces<ImportAgentResponse>(StatusCodes.Status201Created).RequirePermission(Permission.Create, WriteScope).Audited("agent.import");

        var catalog = endpoints.MapApiGroup("catalog", "Agents").Protected();
        catalog.MapGet("/nodes", NodesAsync).WithName("ListNodeTypes").Produces<IReadOnlyList<NodeCatalogItem>>().RequirePermission(Permission.Read, ReadScope);
        catalog.MapGet("/tools", ToolsAsync).WithName("ListTools").Produces<IReadOnlyList<ToolCatalogItem>>().RequirePermission(Permission.Read, ReadScope);
    }

    // The permission filter has resolved the workspace, and the agent where the route names one, before a handler runs.
    private static WorkspaceId Workspace(IWorkspaceContext workspace) => workspace.Current.GetValueOrDefault();

    private static AgentId Agent(string agentId) => AgentId.Parse(agentId);

    private static uint IfMatch(HttpContext context) => EntityTags.IfMatch(context.Request).GetValueOrDefault();

    private static IResult Versioned(Result<VersionedAgent> result, HttpContext context, int status = StatusCodes.Status200OK)
    {
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        EntityTags.Set(context.Response, result.Value.Version);
        return status == StatusCodes.Status201Created
            ? Results.Created(new Uri($"/api/v1/agents/{result.Value.Agent.Id}", UriKind.Relative), result.Value.Agent)
            : Results.Ok(result.Value.Agent);
    }

    // A draft carries the entity tag of the agent's row, which a save of the draft or a change of the agent needs.
    private static IResult Versioned(Result<VersionedDraft> result, HttpContext context)
    {
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        EntityTags.Set(context.Response, result.Value.Version);
        return Results.Ok(result.Value.Draft);
    }

    private static async Task<IResult> ListAsync(PageRequest page, string? search, [FromQuery(Name = "tag")] string[]? tags, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new ListAgentsQuery(Workspace(workspace), search, tags ?? [], page), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> CreateAsync(CreateAgentRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        Versioned(await dispatcher.SendAsync(new CreateAgentCommand(Workspace(workspace), request), context.RequestAborted).ConfigureAwait(false), context, StatusCodes.Status201Created);

    private static async Task<IResult> GetAsync(string agentId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        Versioned(await dispatcher.QueryAsync(new GetAgentQuery(Workspace(workspace), Agent(agentId)), context.RequestAborted).ConfigureAwait(false), context);

    private static async Task<IResult> UpdateAsync(string agentId, UpdateAgentRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        Versioned(await dispatcher.SendAsync(new UpdateAgentCommand(Workspace(workspace), Agent(agentId), request, IfMatch(context)), context.RequestAborted).ConfigureAwait(false), context);

    private static async Task<IResult> DeleteAsync(string agentId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new DeleteAgentCommand(Workspace(workspace), Agent(agentId)), context.RequestAborted).ConfigureAwait(false);
        return result.Match(_ => Results.NoContent(), error => error.ToProblem());
    }

    private static async Task<IResult> SetTagsAsync(string agentId, SetTagsRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        Versioned(await dispatcher.SendAsync(new SetTagsCommand(Workspace(workspace), Agent(agentId), request), context.RequestAborted).ConfigureAwait(false), context);

    private static async Task<IResult> GetDraftAsync(string agentId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        Versioned(await dispatcher.QueryAsync(new GetDraftQuery(Workspace(workspace), Agent(agentId)), context.RequestAborted).ConfigureAwait(false), context);

    private static async Task<IResult> SaveDraftAsync(string agentId, SaveDraftRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        Versioned(await dispatcher.SendAsync(new SaveDraftCommand(Workspace(workspace), Agent(agentId), request, IfMatch(context)), context.RequestAborted).ConfigureAwait(false), context);

    private static async Task<IResult> ValidateAsync(string agentId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new ValidateDraftQuery(Workspace(workspace), Agent(agentId)), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> PublishAsync(string agentId, PublishAgentRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new PublishAgentCommand(Workspace(workspace), Agent(agentId), request), context.RequestAborted).ConfigureAwait(false);
        return result.Match(version => Results.Created(new Uri($"/api/v1/agents/{agentId}/versions/{version.Number}", UriKind.Relative), version), error => error.ToProblem());
    }

    private static async Task<IResult> ListVersionsAsync(string agentId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new ListVersionsQuery(Workspace(workspace), Agent(agentId)), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> GetVersionAsync(string agentId, int number, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new GetVersionQuery(Workspace(workspace), Agent(agentId), number), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> RenameVersionAsync(string agentId, int number, RenameVersionRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.SendAsync(new RenameVersionCommand(Workspace(workspace), Agent(agentId), number, request), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> RestoreVersionAsync(string agentId, int number, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        Versioned(await dispatcher.SendAsync(new RestoreVersionCommand(Workspace(workspace), Agent(agentId), number), context.RequestAborted).ConfigureAwait(false), context);

    private static async Task<IResult> DeleteVersionAsync(string agentId, int number, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new DeleteVersionCommand(Workspace(workspace), Agent(agentId), number), context.RequestAborted).ConfigureAwait(false);
        return result.Match(_ => Results.NoContent(), error => error.ToProblem());
    }

    private static async Task<IResult> ExportAsync(string agentId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new ExportAgentQuery(Workspace(workspace), Agent(agentId)), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> ImportAsync(AgentExport export, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new ImportAgentCommand(Workspace(workspace), export), context.RequestAborted).ConfigureAwait(false);
        return result.Match(imported => Results.Created(new Uri($"/api/v1/agents/{imported.Agent.Id}", UriKind.Relative), imported), error => error.ToProblem());
    }

    private static async Task<IResult> TemplatesAsync(string? locale, string? category, IDispatcher dispatcher, HttpContext context) =>
        (await dispatcher.QueryAsync(new ListTemplatesQuery(locale, category), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> NodesAsync(string? kind, IDispatcher dispatcher, HttpContext context) =>
        (await dispatcher.QueryAsync(new NodeCatalogQuery(kind), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> ToolsAsync(IDispatcher dispatcher, HttpContext context) =>
        (await dispatcher.QueryAsync(new ToolCatalogQuery(), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();
}
