using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using PrismRag.Conversations.Application;
using PrismRag.Conversations.Contracts;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PageRequest = PrismRag.Infrastructure.Api.PageRequest;

namespace PrismRag.Conversations.Endpoints;

/// <summary>
/// The Conversations module's routes: assistants (FR-CHAT-001), private to their creator (FR-ID-023). A member lists
/// their own; editors and above create; only the creator reads, changes, copies and deletes one, and anyone else is told
/// it does not exist. A change carries the <c>If-Match</c> of the version it was made from.
/// </summary>
internal sealed class ConversationsEndpointModule : IEndpointModule
{
    /// <summary>The scope a key needs for assistants: they are what it chats with.</summary>
    public const string ChatScope = "chat:use";

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var assistants = endpoints.MapApiGroup("assistants", "Conversations").Protected();
        assistants.MapGet("/", ListAsync).WithName("ListAssistants").Produces<Page<AssistantDto>>().RequirePermission(Permission.Read, ChatScope);
        assistants.MapPost("/", CreateAsync).WithName("CreateAssistant").Produces<AssistantDto>(StatusCodes.Status201Created).RequirePermission(Permission.Create, ChatScope);
        assistants.MapGet("/{assistantId}", GetAsync).WithName("GetAssistant").Produces<AssistantDto>().RequirePermission(Permission.Read, ChatScope, ConversationsResources.Assistant);
        assistants.MapPut("/{assistantId}", UpdateAsync).WithName("UpdateAssistant").Produces<AssistantDto>()
            .RequirePermission(Permission.Edit, ChatScope, ConversationsResources.Assistant).RequireIfMatch().Audited("assistant.update", ConversationsResources.Assistant, ConversationsResources.AssistantRouteValue);
        assistants.MapDelete("/{assistantId}", DeleteAsync).WithName("DeleteAssistant").Produces(StatusCodes.Status204NoContent)
            .RequirePermission(Permission.Delete, ChatScope, ConversationsResources.Assistant).Audited("assistant.delete", ConversationsResources.Assistant, ConversationsResources.AssistantRouteValue);
        assistants.MapPost("/{assistantId}:duplicate", DuplicateAsync).WithName("DuplicateAssistant").Produces<AssistantDto>(StatusCodes.Status201Created)
            .RequirePermission(Permission.Create, ChatScope, ConversationsResources.Assistant);
    }

    private static WorkspaceId Workspace(IWorkspaceContext workspace) => workspace.Current.GetValueOrDefault();

    private static AssistantId Assistant(string assistantId) => AssistantId.Parse(assistantId);

    private static async Task<IResult> ListAsync(PageRequest page, string? search, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new ListAssistantsQuery(Workspace(workspace), search, page), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> CreateAsync(AssistantRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        Versioned(await dispatcher.SendAsync(new CreateAssistantCommand(Workspace(workspace), request), context.RequestAborted).ConfigureAwait(false), context, StatusCodes.Status201Created);

    private static async Task<IResult> GetAsync(string assistantId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        Versioned(await dispatcher.QueryAsync(new GetAssistantQuery(Workspace(workspace), Assistant(assistantId)), context.RequestAborted).ConfigureAwait(false), context);

    private static async Task<IResult> UpdateAsync(string assistantId, AssistantRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        // The If-Match filter has checked that the header names a tag.
        var ifMatch = EntityTags.IfMatch(context.Request).GetValueOrDefault();
        return Versioned(await dispatcher.SendAsync(new UpdateAssistantCommand(Workspace(workspace), Assistant(assistantId), request, ifMatch), context.RequestAborted).ConfigureAwait(false), context);
    }

    private static async Task<IResult> DuplicateAsync(string assistantId, DuplicateAssistantRequest? request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        Versioned(await dispatcher.SendAsync(new DuplicateAssistantCommand(Workspace(workspace), Assistant(assistantId), request ?? new DuplicateAssistantRequest()), context.RequestAborted).ConfigureAwait(false), context, StatusCodes.Status201Created);

    private static async Task<IResult> DeleteAsync(string assistantId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new DeleteAssistantCommand(Workspace(workspace), Assistant(assistantId)), context.RequestAborted).ConfigureAwait(false);
        return result.Match(_ => Results.NoContent(), error => error.ToProblem());
    }

    private static IResult Versioned(Result<VersionedAssistant> result, HttpContext context, int status = StatusCodes.Status200OK)
    {
        if (result.IsFailure)
        {
            return result.Error.ToProblem();
        }

        EntityTags.Set(context.Response, result.Value.Version);
        return status == StatusCodes.Status201Created
            ? Results.Created(new Uri($"/api/v1/assistants/{result.Value.Assistant.Id}", UriKind.Relative), result.Value.Assistant)
            : Results.Ok(result.Value.Assistant);
    }
}
