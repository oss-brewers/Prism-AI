using PrismRag.Abstractions.Access;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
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
/// it does not exist. A change carries the <c>If-Match</c> of the version it was made from. The conversations of an
/// assistant (FR-CHAT-014, 015) are its creator's: reading the assistant is what they need, whatever their role now.
/// </summary>
internal sealed class ConversationsEndpointModule : IEndpointModule
{
    /// <summary>The scope a key needs for assistants: they are what it chats with.</summary>
    public const string ChatScope = "chat:use";

    /// <summary>The images an avatar may be.</summary>
    private static readonly string[] _avatarMediaTypes = ["image/png", "image/jpeg", "image/webp"];

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        // The web search providers an assistant may use (FR-CHAT-012): the enabled plugins, which a client offers.
        endpoints.MapApiGroup("web-search-providers", "Conversations").Protected()
            .MapGet("/", (IEnumerable<PrismRag.Abstractions.Retrieval.IWebSearchProvider> providers) => Results.Ok(providers
                .Select(provider => new WebSearchProviderDto(provider.Descriptor.Id, provider.Descriptor.DisplayName, provider.Descriptor.RequiresCredential))
                .OrderBy(provider => provider.Id, StringComparer.Ordinal).ToList()))
            .WithName("ListWebSearchProviders").Produces<IReadOnlyList<WebSearchProviderDto>>().RequirePermission(Permission.Read, ChatScope);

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
        assistants.MapPut("/{assistantId}/avatar", SetAvatarAsync).WithName("SetAssistantAvatar").Produces<AssistantDto>()
            .RequirePermission(Permission.Edit, ChatScope, ConversationsResources.Assistant).WithStreamedBody(_ => AssistantAvatars.MaximumBytes + 1, [.. _avatarMediaTypes, "application/octet-stream"])
            .Audited("assistant.avatar", ConversationsResources.Assistant, ConversationsResources.AssistantRouteValue);
        assistants.MapGet("/{assistantId}/avatar", GetAvatarAsync).WithName("GetAssistantAvatar").Produces<Stream>(StatusCodes.Status200OK, _avatarMediaTypes[0], _avatarMediaTypes[1..])
            .RequirePermission(Permission.Read, ChatScope, ConversationsResources.Assistant);
        assistants.MapDelete("/{assistantId}/avatar", RemoveAvatarAsync).WithName("RemoveAssistantAvatar").Produces<AssistantDto>()
            .RequirePermission(Permission.Edit, ChatScope, ConversationsResources.Assistant).Audited("assistant.avatar", ConversationsResources.Assistant, ConversationsResources.AssistantRouteValue);

        // The agentic instruction template (FR-RET-052): the assistant's own, or the shipped one after a reset.
        assistants.MapGet("/{assistantId}/agentic-template", GetAgenticTemplateAsync).WithName("GetAgenticTemplate").Produces<AgenticTemplateDto>()
            .RequirePermission(Permission.Read, ChatScope, ConversationsResources.Assistant);
        assistants.MapPut("/{assistantId}/agentic-template", SetAgenticTemplateAsync).WithName("SetAgenticTemplate").Produces<AgenticTemplateDto>()
            .RequirePermission(Permission.Edit, ChatScope, ConversationsResources.Assistant).Audited("assistant.agentic_template", ConversationsResources.Assistant, ConversationsResources.AssistantRouteValue);
        assistants.MapDelete("/{assistantId}/agentic-template", ResetAgenticTemplateAsync).WithName("ResetAgenticTemplate").Produces<AgenticTemplateDto>()
            .RequirePermission(Permission.Edit, ChatScope, ConversationsResources.Assistant).Audited("assistant.agentic_template", ConversationsResources.Assistant, ConversationsResources.AssistantRouteValue);

        var conversations = endpoints.MapApiGroup("assistants/{assistantId}/conversations", "Conversations").Protected();
        conversations.MapGet("/", ListConversationsAsync).WithName("ListConversations").Produces<Page<ConversationDto>>().RequirePermission(Permission.Read, ChatScope, ConversationsResources.Assistant);
        conversations.MapPost("/", CreateConversationAsync).WithName("CreateConversation").Produces<ConversationDto>(StatusCodes.Status201Created).RequirePermission(Permission.Read, ChatScope, ConversationsResources.Assistant);
        conversations.MapDelete("/", DeleteConversationsAsync).WithName("DeleteConversations").Produces<DeleteConversationsResponse>().RequirePermission(Permission.Read, ChatScope, ConversationsResources.Assistant);
        conversations.MapGet("/{conversationId}", GetConversationAsync).WithName("GetConversation").Produces<ConversationDetailDto>().RequirePermission(Permission.Read, ChatScope, ConversationsResources.Assistant);
        conversations.MapPatch("/{conversationId}", RenameConversationAsync).WithName("RenameConversation").Produces<ConversationDto>().RequirePermission(Permission.Read, ChatScope, ConversationsResources.Assistant);
        conversations.MapDelete("/{conversationId}", DeleteConversationAsync).WithName("DeleteConversation").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.Read, ChatScope, ConversationsResources.Assistant);
        conversations.MapDelete("/{conversationId}/messages/{messageId}", DeleteExchangeAsync).WithName("DeleteExchange").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.Read, ChatScope, ConversationsResources.Assistant);
        conversations.MapPut("/{conversationId}/messages/{messageId}/feedback", SetFeedbackAsync).WithName("SetMessageFeedback").Produces<MessageDto>().RequirePermission(Permission.Read, ChatScope, ConversationsResources.Assistant);
    }

    private static WorkspaceId Workspace(IWorkspaceContext workspace) => workspace.Current.GetValueOrDefault();

    private static AssistantId Assistant(string assistantId) => AssistantId.Parse(assistantId);

    // An id that does not parse names no conversation or message, which the handlers answer as not found.
    private static ConversationId Conversation(string conversationId) => ConversationId.TryParse(conversationId, out var id) ? id : default;

    private static Guid Message(string messageId) => Guid.TryParse(messageId, out var id) ? id : Guid.Empty;

    private static async Task<IResult> ListConversationsAsync(string assistantId, PageRequest page, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new ListConversationsQuery(Workspace(workspace), Assistant(assistantId), page), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> CreateConversationAsync(string assistantId, CreateConversationRequest? request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new CreateConversationCommand(Workspace(workspace), Assistant(assistantId), request ?? new CreateConversationRequest()), context.RequestAborted).ConfigureAwait(false);
        return result.Match(created => Results.Created(new Uri($"/api/v1/assistants/{assistantId}/conversations/{created.Id}", UriKind.Relative), created), error => error.ToProblem());
    }

    private static async Task<IResult> DeleteConversationsAsync(string assistantId, [FromBody] DeleteConversationsRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.SendAsync(new DeleteConversationsCommand(Workspace(workspace), Assistant(assistantId), request), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> GetConversationAsync(string assistantId, string conversationId, PageRequest page, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new GetConversationQuery(Workspace(workspace), Assistant(assistantId), Conversation(conversationId), page), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> RenameConversationAsync(string assistantId, string conversationId, RenameConversationRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.SendAsync(new RenameConversationCommand(Workspace(workspace), Assistant(assistantId), Conversation(conversationId), request), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> DeleteConversationAsync(string assistantId, string conversationId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new DeleteConversationCommand(Workspace(workspace), Assistant(assistantId), Conversation(conversationId)), context.RequestAborted).ConfigureAwait(false);
        return result.Match(_ => Results.NoContent(), error => error.ToProblem());
    }

    private static async Task<IResult> DeleteExchangeAsync(string assistantId, string conversationId, string messageId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        var result = await dispatcher.SendAsync(new DeleteExchangeCommand(Workspace(workspace), Assistant(assistantId), Conversation(conversationId), Message(messageId)), context.RequestAborted).ConfigureAwait(false);
        return result.Match(_ => Results.NoContent(), error => error.ToProblem());
    }

    private static async Task<IResult> SetFeedbackAsync(string assistantId, string conversationId, string messageId, MessageFeedback? feedback, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.SendAsync(new SetMessageFeedbackCommand(Workspace(workspace), Assistant(assistantId), Conversation(conversationId), Message(messageId), feedback), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();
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

    private static async Task<IResult> SetAvatarAsync(string assistantId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        Versioned(await dispatcher.SendAsync(new SetAssistantAvatarCommand(Workspace(workspace), Assistant(assistantId), context.Request.Body), context.RequestAborted).ConfigureAwait(false), context);

    private static async Task<IResult> RemoveAvatarAsync(string assistantId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        Versioned(await dispatcher.SendAsync(new RemoveAssistantAvatarCommand(Workspace(workspace), Assistant(assistantId)), context.RequestAborted).ConfigureAwait(false), context);

    // The image is the caller's own, so a cache may keep it for them only; its version is its tag.
    private static async Task<IResult> GetAvatarAsync(string assistantId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context)
    {
        var found = await dispatcher.QueryAsync(new GetAssistantAvatarQuery(Workspace(workspace), Assistant(assistantId)), context.RequestAborted).ConfigureAwait(false);
        if (found.IsFailure)
        {
            return found.Error.ToProblem();
        }

        context.Response.Headers.CacheControl = "private, max-age=3600";
        return Results.File(found.Value.Content, found.Value.MediaType, entityTag: new Microsoft.Net.Http.Headers.EntityTagHeaderValue($"\"{found.Value.Version}\""));
    }

    private static async Task<IResult> GetAgenticTemplateAsync(string assistantId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.QueryAsync(new GetAgenticTemplateQuery(Workspace(workspace), Assistant(assistantId)), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> SetAgenticTemplateAsync(string assistantId, AgenticTemplateRequest request, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.SendAsync(new SetAgenticTemplateCommand(Workspace(workspace), Assistant(assistantId), request?.Template ?? string.Empty), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

    private static async Task<IResult> ResetAgenticTemplateAsync(string assistantId, IDispatcher dispatcher, IWorkspaceContext workspace, HttpContext context) =>
        (await dispatcher.SendAsync(new SetAgenticTemplateCommand(Workspace(workspace), Assistant(assistantId), null), context.RequestAborted).ConfigureAwait(false)).ToHttpResult();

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
