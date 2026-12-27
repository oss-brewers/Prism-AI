using PrismRag.Abstractions.Access;
using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Domain;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Identity.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Application;

/// <summary>Who a visitor of a public assistant is answered as: its owner, in conversations kept apart for the visitor.</summary>
/// <param name="User">The assistant's owner.</param>
/// <param name="ExternalUser"><c>embed:{token}:{visitor}</c>.</param>
internal sealed record VisitorActor(UserId User, string ExternalUser);

/// <summary>
/// How an assistant is published for the public (FR-CHAT-019): its public flag, and the embed tokens that open its page and
/// widget, issued through the Identity module for the kind <c>assistant</c>. A visitor's questions are answered as its
/// owner, in conversations of the visitor's own, which neither the owner's lists nor another visitor see.
/// </summary>
internal sealed class AssistantPublishing(ConversationsDbContext context, IWorkspaceContext workspace, IEmbedTokens tokens, TimeProvider timeProvider)
{
    private static readonly Error _notPublic = Error.NotFound(ConversationsErrors.NotPublic, "There is no public assistant of this id.");

    public async Task<Result<AssistantPublishSettingsDto>> GetAsync(AssistantId assistantId, CancellationToken cancellationToken) =>
        await Assistants.FindOwnAsync(context, workspace, assistantId, cancellationToken).ConfigureAwait(false) is { } assistant
            ? new AssistantPublishSettingsDto(assistant.IsPublic)
            : Assistants.NotFound;

    public async Task<Result<AssistantPublishSettingsDto>> SetAsync(AssistantId assistantId, AssistantPublishSettingsDto settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (await Assistants.FindOwnAsync(context, workspace, assistantId, cancellationToken).ConfigureAwait(false) is not { } assistant)
        {
            return Assistants.NotFound;
        }

        assistant.Publishing(settings.Public, timeProvider.GetUtcNow());
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new AssistantPublishSettingsDto(assistant.IsPublic);
    }

    public async Task<Result<IssuedEmbedTokenResponse>> IssueAsync(WorkspaceId workspaceId, AssistantId assistantId, IssueAssistantEmbedTokenRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (workspace.User is not { } user || await Assistants.FindOwnAsync(context, workspace, assistantId, cancellationToken).ConfigureAwait(false) is not { } assistant)
        {
            return Assistants.NotFound;
        }

        if (!assistant.IsPublic)
        {
            return Error.Conflict(ConversationsErrors.NotPublic, "Open the assistant to the public before issuing embed tokens for it.");
        }

        return await tokens.IssueAsync(user, workspaceId, new IssueEmbedTokenRequest(ConversationsResources.Assistant, assistantId.ToString(), request.AllowedOrigins ?? [], request.ExpiresAt), cancellationToken).ConfigureAwait(false);
    }

    public async Task<Result> RevokeAsync(WorkspaceId workspaceId, AssistantId assistantId, Guid token, CancellationToken cancellationToken)
    {
        if (workspace.User is not { } user)
        {
            return Assistants.NotFound;
        }

        var revoked = await tokens.RevokeAsync(user, workspaceId, ConversationsResources.Assistant, assistantId.ToString(), token, cancellationToken).ConfigureAwait(false);
        return revoked.IsFailure ? revoked.Error : Result.Success();
    }

    /// <summary>
    /// The public assistant an embed token opens, and who its visitor is: no grant, a grant for another resource, or an
    /// assistant no longer public is not found, so that whether it exists is not said; a visitor sends an id of their own.
    /// </summary>
    public async Task<Result<(Assistant Assistant, VisitorActor? Visitor)>> OpenAsync(EmbedGrant? grant, string assistantId, string? visitor, bool needsVisitor, CancellationToken cancellationToken)
    {
        if (grant is null || !grant.Opens(ConversationsResources.Assistant, assistantId) || !AssistantId.TryParse(assistantId, out var id)
            || await context.Assistants.Live().AsNoTracking().FirstOrDefaultAsync(assistant => assistant.Id == id && assistant.IsPublic, cancellationToken).ConfigureAwait(false) is not { } found)
        {
            return _notPublic;
        }

        if (!needsVisitor)
        {
            return (found, null);
        }

        if (string.IsNullOrWhiteSpace(visitor) || visitor.Length > PublicVisitors.MaximumLength || !visitor.All(character => char.IsAsciiLetterOrDigit(character) || character is '-' or '_'))
        {
            return new ValidationError([new(PublicVisitors.Header, $"Send an id of the visitor's own in {PublicVisitors.Header}: 1 to {PublicVisitors.MaximumLength} letters, digits, hyphens or underscores.")], ConversationsErrors.VisitorMissing);
        }

        return (found, new VisitorActor(found.OwnerUserId, $"embed:{grant.TokenId:N}:{visitor}"));
    }

    public static PublicAssistantDto Describe(Assistant assistant)
    {
        ArgumentNullException.ThrowIfNull(assistant);
        return new PublicAssistantDto(assistant.Id, assistant.Name, assistant.Description, assistant.Greeting);
    }

    /// <summary>A visitor's conversations with the assistant, the most recent first.</summary>
    public async Task<IReadOnlyList<ConversationDto>> VisitorConversationsAsync(Assistant assistant, VisitorActor visitor, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(assistant);
        ArgumentNullException.ThrowIfNull(visitor);
        var rows = await context.Conversations.AsNoTracking()
            .Where(conversation => conversation.AssistantId == assistant.Id && conversation.OwnerUserId == visitor.User && conversation.ExternalUser == visitor.ExternalUser)
            .OrderByDescending(conversation => conversation.LastMessageAt ?? conversation.CreatedAt).ThenByDescending(conversation => conversation.Id)
            .Take(100).ToListAsync(cancellationToken).ConfigureAwait(false);
        return [.. rows.Select(Conversations.ToDto)];
    }
}

/// <summary>
/// The feedback on an assistant's answers as CSV (FR-CHAT-015): every rated answer of its conversations, its members' and
/// its visitors' alike, answered in the range, with the question it answered. A cell that a spreadsheet would read as a
/// formula is quoted with a leading apostrophe.
/// </summary>
internal sealed class FeedbackExport(ConversationsDbContext context, IWorkspaceContext workspace)
{
    /// <summary>The most rows one export holds.</summary>
    public const int MaximumRows = 50_000;

    public async Task<Result<string>> ExportAsync(AssistantId assistantId, DateTimeOffset? from, DateTimeOffset? to, CancellationToken cancellationToken)
    {
        if (await Assistants.FindOwnAsync(context, workspace, assistantId, cancellationToken).ConfigureAwait(false) is null)
        {
            return Assistants.NotFound;
        }

        var conversations = context.Conversations.Where(conversation => conversation.AssistantId == assistantId).Select(conversation => conversation.Id);
        var rated = context.Messages.AsNoTracking().Where(message => conversations.Contains(message.ConversationId) && message.Feedback != null);
        if (from is { } start)
        {
            rated = rated.Where(message => message.CreatedAt >= start);
        }

        if (to is { } end)
        {
            rated = rated.Where(message => message.CreatedAt < end);
        }

        var answers = await rated.OrderBy(message => message.CreatedAt).ThenBy(message => message.Id).Take(MaximumRows).ToListAsync(cancellationToken).ConfigureAwait(false);
        var questionKeys = answers.Select(answer => new { answer.ConversationId, Seq = answer.Seq - 1 }).ToList();
        var conversationIds = questionKeys.Select(key => key.ConversationId).Distinct().ToList();
        var questions = (await context.Messages.AsNoTracking().Where(message => conversationIds.Contains(message.ConversationId) && message.Role == Message.UserRole).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(message => (message.ConversationId, message.Seq), message => message.Content);

        var csv = new StringBuilder("conversation_id,message_id,answered_at,rating,comment,question,answer\r\n");
        foreach (var answer in answers)
        {
            csv.Append(Cell(answer.ConversationId.ToString())).Append(',')
                .Append(Cell(answer.Id.ToString())).Append(',')
                .Append(Cell(answer.CreatedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture))).Append(',')
                .Append(answer.Feedback!.Rating.ToString(CultureInfo.InvariantCulture)).Append(',')
                .Append(Cell(answer.Feedback.Comment)).Append(',')
                .Append(Cell(questions.GetValueOrDefault((answer.ConversationId, answer.Seq - 1)))).Append(',')
                .Append(Cell(answer.Content)).Append("\r\n");
        }

        return csv.ToString();
    }

    /// <summary>A CSV cell: quoted when it holds a separator, a quote or a line break, and never read as a formula.</summary>
    public static string Cell(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var text = value[0] is '=' or '+' or '-' or '@' or '\t' or '\r' ? "'" + value : value;
        return text.AsSpan().IndexOfAny(",\"\r\n") >= 0 ? "\"" + text.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"" : text;
    }
}
