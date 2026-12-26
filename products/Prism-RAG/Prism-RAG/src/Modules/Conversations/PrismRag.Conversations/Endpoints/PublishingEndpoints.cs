using PrismRag.Abstractions.Operations;
using PrismRag.Abstractions.Access;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using PrismRag.Conversations.Application;
using PrismRag.Conversations.Completions;
using PrismRag.Conversations.Contracts;
using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Api;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Endpoints;

/// <summary>
/// The routes of WP-6.14: files attached to an assistant's conversations (FR-CHAT-013); the export of its answers' feedback
/// (FR-CHAT-015); its publishing and embed tokens; and its public routes (FR-CHAT-019), which an embed token opens for the
/// assistant it names, where a visitor asks questions in conversations of their own.
/// </summary>
internal sealed class PublishingEndpointModule : IEndpointModule
{
    private const string Kind = ConversationsResources.Assistant;

    private const string Embedded = "An embed token opens it; the handler serves only the public assistant the token names.";

    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var scope = ConversationsEndpointModule.ChatScope;
        var assistants = endpoints.MapApiGroup("assistants/{assistantId}", "Conversations").Protected();
        assistants.MapPost("/attachments", async (string assistantId, string? name, ChatAttachments attachments, IWorkspaceContext workspace, HttpContext context) =>
                (await attachments.UploadAsync(workspace.Current.GetValueOrDefault(), Assistant(assistantId), name, context.Request.ContentType, context.Request.Body, context.RequestAborted).ConfigureAwait(false))
                    .Match(created => Results.Created(new Uri($"/api/v1/assistants/{assistantId}/attachments/{created.Id}", UriKind.Relative), created), error => error.ToProblem()))
            .WithName("UploadChatAttachment").Produces<ChatAttachmentDto>(StatusCodes.Status201Created).RequirePermission(Permission.Read, scope, Kind)
            .WithStreamedBody(services => services.GetRequiredService<IOptions<CompletionOptions>>().Value.MaximumAttachmentBytes + 1);
        assistants.MapGet("/attachments/{attachmentId:guid}", async (string assistantId, Guid attachmentId, ChatAttachments attachments, HttpContext context) =>
                (await attachments.GetAsync(Assistant(assistantId), attachmentId, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("GetChatAttachment").Produces<ChatAttachmentDto>().RequirePermission(Permission.Read, scope, Kind);
        assistants.MapGet("/feedback:export", async (string assistantId, DateTimeOffset? from, DateTimeOffset? to, FeedbackExport export, HttpContext context) =>
                (await export.ExportAsync(Assistant(assistantId), from, to, context.RequestAborted).ConfigureAwait(false))
                    .Match(csv => Results.File(Encoding.UTF8.GetBytes(csv), "text/csv; charset=utf-8", $"feedback-{assistantId}.csv"), error => error.ToProblem()))
            .WithName("ExportAssistantFeedback").Produces(StatusCodes.Status200OK, contentType: "text/csv").RequirePermission(Permission.Read, scope, Kind);
        assistants.MapGet("/publishing", async (string assistantId, AssistantPublishing publishing, HttpContext context) =>
                (await publishing.GetAsync(Assistant(assistantId), context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("GetAssistantPublishing").Produces<AssistantPublishSettingsDto>().RequirePermission(Permission.Read, scope, Kind);
        assistants.MapPut("/publishing", async (string assistantId, AssistantPublishSettingsDto settings, AssistantPublishing publishing, HttpContext context) =>
                (await publishing.SetAsync(Assistant(assistantId), settings, context.RequestAborted).ConfigureAwait(false)).ToHttpResult())
            .WithName("SetAssistantPublishing").Produces<AssistantPublishSettingsDto>().RequirePermission(Permission.Edit, scope, Kind).Audited("assistant.publishing", Kind, ConversationsResources.AssistantRouteValue);
        assistants.MapPost("/embed-tokens", async (string assistantId, IssueAssistantEmbedTokenRequest request, AssistantPublishing publishing, IWorkspaceContext workspace, HttpContext context) =>
                (await publishing.IssueAsync(workspace.Current.GetValueOrDefault(), Assistant(assistantId), request, context.RequestAborted).ConfigureAwait(false))
                    .Match(issued => Results.Created(new Uri($"/api/v1/assistants/{assistantId}/embed-tokens/{issued.Id}", UriKind.Relative), issued), error => error.ToProblem()))
            .WithName("IssueAssistantEmbedToken").Produces<IssuedEmbedTokenResponse>(StatusCodes.Status201Created).RequirePermission(Permission.Edit, scope, Kind).Audited("embed_token.issue", Kind, ConversationsResources.AssistantRouteValue);
        assistants.MapDelete("/embed-tokens/{tokenId:guid}", async (string assistantId, Guid tokenId, AssistantPublishing publishing, IWorkspaceContext workspace, HttpContext context) =>
                (await publishing.RevokeAsync(workspace.Current.GetValueOrDefault(), Assistant(assistantId), tokenId, context.RequestAborted).ConfigureAwait(false)).Match(() => Results.NoContent(), error => error.ToProblem()))
            .WithName("RevokeAssistantEmbedToken").Produces(StatusCodes.Status204NoContent).RequirePermission(Permission.Edit, scope, Kind).Audited("embed_token.revoke", Kind, ConversationsResources.AssistantRouteValue);

        // What an embed token opens: the public assistant it names, and nothing else.
        var embedded = endpoints.MapApiGroup("public/assistants", "Conversations").Protected();
        embedded.MapGet("/{assistantId}", async (string assistantId, AssistantPublishing publishing, HttpContext context) =>
            {
                var opened = await publishing.OpenAsync(EmbedGrant.Of(context.User), assistantId, null, needsVisitor: false, context.RequestAborted).ConfigureAwait(false);
                return opened.IsFailure ? opened.Error.ToProblem() : Results.Ok(AssistantPublishing.Describe(opened.Value.Assistant));
            })
            .WithName("GetPublicAssistant").Produces<PublicAssistantDto>().AllowAnonymousBecause(Embedded);
        embedded.MapGet("/{assistantId}/conversations", async (string assistantId, AssistantPublishing publishing, HttpContext context) =>
            {
                var opened = await publishing.OpenAsync(EmbedGrant.Of(context.User), assistantId, Visitor(context), needsVisitor: true, context.RequestAborted).ConfigureAwait(false);
                return opened.IsFailure
                    ? opened.Error.ToProblem()
                    : Results.Ok(await publishing.VisitorConversationsAsync(opened.Value.Assistant, opened.Value.Visitor!, context.RequestAborted).ConfigureAwait(false));
            })
            .WithName("ListPublicAssistantConversations").Produces<IReadOnlyList<ConversationDto>>().AllowAnonymousBecause(Embedded);
        embedded.MapPost("/{assistantId}/completions", async (string assistantId, CompletionRequest request, AssistantPublishing publishing, CompletionService completions, IOptions<CompletionOptions> options, HttpContext context) =>
            {
                var opened = await publishing.OpenAsync(EmbedGrant.Of(context.User), assistantId, Visitor(context), needsVisitor: true, context.RequestAborted).ConfigureAwait(false);
                if (opened.IsFailure)
                {
                    return opened.Error.ToProblem();
                }

                var (assistant, visitor) = opened.Value;
                var aborted = context.RequestAborted;
                var command = new CompletionCommand(assistant.WorkspaceId, assistant.Id, request) { Actor = visitor!.User, ExternalUser = visitor.ExternalUser };
                var started = await completions.StartAsync(command, aborted).ConfigureAwait(false);
                if (started.IsFailure)
                {
                    return started.Error.ToProblem();
                }

                if (!request.Stream)
                {
                    var finished = await started.Value.Finished.WaitAsync(aborted).ConfigureAwait(false);
                    return finished.IsFailure ? finished.Error.ToProblem() : Results.Ok(finished.Value);
                }

                context.Response.Headers["X-Accel-Buffering"] = "no";
                try
                {
                    await EventStreams.WriteAsync(context, started.Value.ReadAsync(0, aborted), options.Value.Heartbeat, aborted).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (aborted.IsCancellationRequested)
                {
                    // The visitor left; the answer is cancelled after the grace period.
                }

                return Results.Empty;
            })
            .WithName("CreatePublicAssistantCompletion").Produces<CompletionResponse>().ProducesAlternate<RouteHandlerBuilder, CompletionEvent>(StatusCodes.Status200OK, "text/event-stream").AllowAnonymousBecause(Embedded)
            .RequireQuota(QuotaAdmissionPoint.CompletionStart);
        embedded.MapPost("/{assistantId}/attachments", async (string assistantId, string? name, AssistantPublishing publishing, ChatAttachments attachments, HttpContext context) =>
            {
                var opened = await publishing.OpenAsync(EmbedGrant.Of(context.User), assistantId, Visitor(context), needsVisitor: true, context.RequestAborted).ConfigureAwait(false);
                if (opened.IsFailure)
                {
                    return opened.Error.ToProblem();
                }

                var (assistant, visitor) = opened.Value;
                return (await attachments.UploadAsync(assistant.WorkspaceId, assistant.Id, name, context.Request.ContentType, context.Request.Body, context.RequestAborted, visitor!.User, visitor.ExternalUser).ConfigureAwait(false))
                    .Match(created => Results.Created(new Uri($"/api/v1/public/assistants/{assistantId}/attachments/{created.Id}", UriKind.Relative), created), error => error.ToProblem());
            })
            .WithName("UploadPublicChatAttachment").Produces<ChatAttachmentDto>(StatusCodes.Status201Created).AllowAnonymousBecause(Embedded)
            .WithStreamedBody(services => services.GetRequiredService<IOptions<CompletionOptions>>().Value.MaximumAttachmentBytes + 1);
    }

    private static string? Visitor(HttpContext context) => context.Request.Headers[PublicVisitors.Header].ToString() is { Length: > 0 } visitor ? visitor : null;

    private static AssistantId Assistant(string assistantId) => AssistantId.TryParse(assistantId, out var id) ? id : default;
}
