using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Models;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Messaging;
using PrismRag.AI.Conversations;
using PrismRag.Conversations.Contracts;
using PrismRag.Conversations.Domain;
using PrismRag.Conversations.Infrastructure;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;
using PageRequest = PrismRag.Infrastructure.Api.PageRequest;

namespace PrismRag.Conversations.Application;

internal sealed record CreateConversationCommand(WorkspaceId Workspace, AssistantId Assistant, CreateConversationRequest Request) : ICommand<ConversationDto>;

internal sealed record RenameConversationCommand(WorkspaceId Workspace, AssistantId Assistant, ConversationId Conversation, RenameConversationRequest Request) : ICommand<ConversationDto>;

internal sealed record DeleteConversationCommand(WorkspaceId Workspace, AssistantId Assistant, ConversationId Conversation) : ICommand<bool>;

internal sealed record DeleteConversationsCommand(WorkspaceId Workspace, AssistantId Assistant, DeleteConversationsRequest Request) : ICommand<DeleteConversationsResponse>;

internal sealed record DeleteExchangeCommand(WorkspaceId Workspace, AssistantId Assistant, ConversationId Conversation, Guid Message) : ICommand<bool>;

internal sealed record SetMessageFeedbackCommand(WorkspaceId Workspace, AssistantId Assistant, ConversationId Conversation, Guid Message, MessageFeedback? Feedback) : ICommand<MessageDto>;

/// <summary>A page of the caller's conversations with an assistant, the most recent first (FR-CHAT-014).</summary>
internal sealed record ListConversationsQuery(WorkspaceId Workspace, AssistantId Assistant, PageRequest Page) : IQuery<Page<ConversationDto>>;

/// <summary>A conversation with a page of its messages, oldest first (FR-CHAT-015).</summary>
internal sealed record GetConversationQuery(WorkspaceId Workspace, AssistantId Assistant, ConversationId Conversation, PageRequest Page) : IQuery<ConversationDetailDto>;

/// <summary>What the conversation handlers share: the views, and finding the caller's own conversation of their own assistant.</summary>
internal static class Conversations
{
    /// <summary>The most conversations one bulk deletion may name.</summary>
    public const int MaximumBulk = 500;

    public static Error NotFound { get; } = Error.NotFound(ConversationsErrors.ConversationNotFound, "There is no such conversation with this assistant, or it is not yours.");

    public static ConversationDto ToDto(Conversation conversation) =>
        new(conversation.Id, conversation.AssistantId, conversation.Title, conversation.MessageCount, conversation.CreatedAt, conversation.LastMessageAt);

    public static MessageDto ToDto(Message message) =>
        new(message.Id, message.Seq, message.Role, message.Content, message.Reasoning, message.Mode, message.Usage, message.FinishReason, message.Citations, message.References, message.Feedback, message.CreatedAt);

    /// <summary>
    /// The caller's conversations with their own assistant; none when the assistant is not theirs. Without an external user
    /// they are the caller's own; with one, a visitor's of its public page (FR-CHAT-019), which the caller's own leave out.
    /// </summary>
    public static IQueryable<Conversation> Own(ConversationsDbContext context, IWorkspaceContext workspace, AssistantId assistant, string? externalUser = null)
    {
        if (workspace.User is not { } user)
        {
            return context.Conversations.Where(_ => false);
        }

        var own = context.Conversations.Where(conversation => conversation.AssistantId == assistant && conversation.OwnerUserId == user
            && context.Assistants.Any(owner => owner.Id == assistant && owner.OwnerUserId == user && owner.DeletedAt == null));
        return externalUser is null ? own.Where(conversation => conversation.ExternalUser == null) : own.Where(conversation => conversation.ExternalUser == externalUser);
    }

    public static Task<Conversation?> FindAsync(ConversationsDbContext context, IWorkspaceContext workspace, AssistantId assistant, ConversationId conversation, bool withMessages, CancellationToken cancellationToken, string? externalUser = null)
    {
        var own = Own(context, workspace, assistant, externalUser).Where(found => found.Id == conversation);
        return (withMessages ? own.Include(found => found.Messages.OrderBy(message => message.Seq)) : own).FirstOrDefaultAsync(cancellationToken);
    }
}

internal sealed class CreateConversationHandler(ConversationsDbContext context, IWorkspaceContext workspace, TimeProvider timeProvider) : ICommandHandler<CreateConversationCommand, ConversationDto>
{
    public async Task<Result<ConversationDto>> HandleAsync(CreateConversationCommand command, CancellationToken cancellationToken)
    {
        if (await Assistants.FindOwnAsync(context, workspace, command.Assistant, cancellationToken).ConfigureAwait(false) is not { } assistant)
        {
            return Assistants.NotFound;
        }

        var started = Conversation.Start(ConversationId.New(new IdFactory(timeProvider)), command.Workspace, assistant.Id, assistant.OwnerUserId, command.Request.Title, timeProvider.GetUtcNow());
        if (started.IsFailure)
        {
            return started.Error;
        }

        context.Conversations.Add(started.Value);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Conversations.ToDto(started.Value);
    }
}

internal sealed class RenameConversationHandler(ConversationsDbContext context, IWorkspaceContext workspace) : ICommandHandler<RenameConversationCommand, ConversationDto>
{
    public async Task<Result<ConversationDto>> HandleAsync(RenameConversationCommand command, CancellationToken cancellationToken)
    {
        if (await Conversations.FindAsync(context, workspace, command.Assistant, command.Conversation, withMessages: false, cancellationToken).ConfigureAwait(false) is not { } conversation)
        {
            return Conversations.NotFound;
        }

        var renamed = conversation.Rename(command.Request.Title);
        if (renamed.IsFailure)
        {
            return renamed.Error;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Conversations.ToDto(conversation);
    }
}

internal sealed class DeleteConversationHandler(ConversationsDbContext context, IWorkspaceContext workspace) : ICommandHandler<DeleteConversationCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(DeleteConversationCommand command, CancellationToken cancellationToken)
    {
        if (await Conversations.FindAsync(context, workspace, command.Assistant, command.Conversation, withMessages: false, cancellationToken).ConfigureAwait(false) is not { } conversation)
        {
            return Conversations.NotFound;
        }

        context.Conversations.Remove(conversation);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}

internal sealed class DeleteConversationsHandler(ConversationsDbContext context, IWorkspaceContext workspace) : ICommandHandler<DeleteConversationsCommand, DeleteConversationsResponse>
{
    public async Task<Result<DeleteConversationsResponse>> HandleAsync(DeleteConversationsCommand command, CancellationToken cancellationToken)
    {
        if (command.Request.Conversations is not { Count: > 0 and <= Conversations.MaximumBulk } named)
        {
            return new ValidationError([new("conversations", $"Name 1 to {Conversations.MaximumBulk} conversations.")], ConversationsErrors.ConversationInvalid);
        }

        var ids = named.Distinct().ToList();
        var found = await Conversations.Own(context, workspace, command.Assistant).Where(conversation => ids.Contains(conversation.Id)).ToListAsync(cancellationToken).ConfigureAwait(false);
        context.Conversations.RemoveRange(found);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return new DeleteConversationsResponse(found.Count);
    }
}

internal sealed class DeleteExchangeHandler(ConversationsDbContext context, IWorkspaceContext workspace) : ICommandHandler<DeleteExchangeCommand, bool>
{
    public async Task<Result<bool>> HandleAsync(DeleteExchangeCommand command, CancellationToken cancellationToken)
    {
        if (await Conversations.FindAsync(context, workspace, command.Assistant, command.Conversation, withMessages: true, cancellationToken).ConfigureAwait(false) is not { } conversation)
        {
            return Conversations.NotFound;
        }

        var removed = conversation.DeleteExchange(command.Message);
        if (removed.IsFailure)
        {
            return removed.Error;
        }

        context.Messages.RemoveRange(removed.Value);
        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return true;
    }
}

internal sealed class SetMessageFeedbackHandler(ConversationsDbContext context, IWorkspaceContext workspace, TimeProvider timeProvider) : ICommandHandler<SetMessageFeedbackCommand, MessageDto>
{
    public async Task<Result<MessageDto>> HandleAsync(SetMessageFeedbackCommand command, CancellationToken cancellationToken)
    {
        if (await Conversations.FindAsync(context, workspace, command.Assistant, command.Conversation, withMessages: true, cancellationToken).ConfigureAwait(false) is not { } conversation)
        {
            return Conversations.NotFound;
        }

        var set = conversation.SetFeedback(command.Message, command.Feedback, timeProvider.GetUtcNow());
        if (set.IsFailure)
        {
            return set.Error;
        }

        await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return Conversations.ToDto(conversation.Messages.Single(message => message.Id == command.Message));
    }
}

internal sealed class ListConversationsHandler(ConversationsDbContext context, IWorkspaceContext workspace) : IQueryHandler<ListConversationsQuery, Page<ConversationDto>>
{
    public async Task<Result<Page<ConversationDto>>> HandleAsync(ListConversationsQuery query, CancellationToken cancellationToken)
    {
        if (await Assistants.FindOwnAsync(context, workspace, query.Assistant, cancellationToken).ConfigureAwait(false) is null)
        {
            return Assistants.NotFound;
        }

        // The most recent first: by the last message, or by the start for a conversation without one.
        var own = Conversations.Own(context, workspace, query.Assistant).AsNoTracking();
        var page = query.Page;
        var offset = Positions.Offset(page.Cursor);
        var rows = await own.OrderByDescending(conversation => conversation.LastMessageAt ?? conversation.CreatedAt).ThenByDescending(conversation => conversation.Id)
            .Skip(offset).Take(page.Limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new Page<ConversationDto>(
            [.. rows.Take(page.Limit).Select(Conversations.ToDto)],
            rows.Count > page.Limit ? Positions.At(offset + page.Limit) : null,
            page.IncludeTotal ? await own.LongCountAsync(cancellationToken).ConfigureAwait(false) : null);
    }
}

internal sealed class GetConversationHandler(ConversationsDbContext context, IWorkspaceContext workspace) : IQueryHandler<GetConversationQuery, ConversationDetailDto>
{
    public async Task<Result<ConversationDetailDto>> HandleAsync(GetConversationQuery query, CancellationToken cancellationToken)
    {
        if (await Conversations.FindAsync(context, workspace, query.Assistant, query.Conversation, withMessages: false, cancellationToken).ConfigureAwait(false) is not { } conversation)
        {
            return Conversations.NotFound;
        }

        var offset = Positions.Offset(query.Page.Cursor);
        var messages = await context.Messages.AsNoTracking().Where(message => message.ConversationId == conversation.Id).OrderBy(message => message.Seq)
            .Skip(offset).Take(query.Page.Limit + 1).ToListAsync(cancellationToken).ConfigureAwait(false);
        return new ConversationDetailDto(
            Conversations.ToDto(conversation),
            [.. messages.Take(query.Page.Limit).Select(Conversations.ToDto)],
            messages.Count > query.Page.Limit ? Positions.At(offset + query.Page.Limit) : null);
    }
}

/// <summary>Positions in a list as opaque cursors.</summary>
internal static class Positions
{
    public static int Offset(string? cursor) =>
        cursor is { } text && Cursors.Decode(text) is { } decoded && decoded.StartsWith("at:", StringComparison.Ordinal)
            && int.TryParse(decoded.AsSpan(3), NumberStyles.None, CultureInfo.InvariantCulture, out var at) ? at : 0;

    public static string At(int offset) => Cursors.Encode("at:" + offset.ToString(CultureInfo.InvariantCulture));
}

/// <summary>The messages of a conversation as the history of an agent reads them (<see cref="IConversationHistoryReader"/>).</summary>
internal sealed class ConversationHistoryReader(ConversationsDbContext context) : IConversationHistoryReader
{
    public async Task<IReadOnlyList<HistoryMessage>> ReadAsync(ConversationId conversation, CancellationToken cancellationToken) =>
        await context.Messages.AsNoTracking().Where(message => message.ConversationId == conversation).OrderBy(message => message.Seq)
            .Select(message => new HistoryMessage(message.Role, message.Content, message.Reasoning))
            .ToListAsync(cancellationToken).ConfigureAwait(false);
}

/// <summary>The title of a conversation after its first exchange, which a short model call gives it (FR-CHAT-014).</summary>
internal sealed record ConversationTitleJob(WorkspaceId Workspace, ConversationId Conversation) : IJobPayload<ConversationTitleJob>
{
    /// <summary>The queue the job runs in, which the workers serve.</summary>
    public const string Queue = "conversations";

    private const string ConversationKey = "conversation";

    public static string JobType => "conversations.title";

    public static ConversationTitleJob FromEnvelope(JobEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return new ConversationTitleJob(envelope.Workspace.GetValueOrDefault(), ConversationId.Parse(envelope.Routing[ConversationKey]));
    }

    public static JobEnvelope Envelope(WorkspaceId workspace, ConversationId conversation, IdFactory ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        return new JobEnvelope
        {
            JobId = ids.NewGuid().ToString("N"),
            Queue = Queue,
            JobType = JobType,
            Workspace = workspace,
            Routing = new Dictionary<string, string>(StringComparer.Ordinal) { [ConversationKey] = conversation.ToString() },
        };
    }

    /// <summary>Schedules the job with the change that completed a conversation's first exchange, in its transaction.</summary>
    public static void ScheduleAfterFirstExchange(IJobScheduler jobs, ConversationsDbContext context, Conversation conversation, IdFactory ids)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(conversation);
        if (conversation.HasFirstExchange)
        {
            jobs.Schedule(context, Envelope(conversation.WorkspaceId, conversation.Id, ids));
        }
    }
}

/// <summary>
/// Titles a conversation from its first exchange with a short call of its assistant's chat model; when the model cannot
/// be reached or answers nothing, the first words of the question are the title. A title the user gave stays.
/// </summary>
internal sealed class ConversationTitleJobHandler(ConversationsDbContext context, IPlatformModelResolver models) : IJobHandler<ConversationTitleJob>
{
    /// <summary>The feature that the model call is counted against.</summary>
    public const string Feature = "conversations.title";

    /// <summary>The longest automatic title.</summary>
    public const int MaximumLength = 80;

    /// <summary>The most words a title taken from the question has.</summary>
    public const int FallbackWords = 8;

    public async Task<JobOutcome> HandleAsync(ConversationTitleJob payload, JobContext jobContext, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(payload);
        var conversation = await context.Conversations.Include(found => found.Messages.OrderBy(message => message.Seq))
            .FirstOrDefaultAsync(found => found.Id == payload.Conversation, cancellationToken).ConfigureAwait(false);
        if (conversation is null || conversation.TitledByUser || conversation.TitledAutomatically
            || conversation.Messages.FirstOrDefault(message => message.Role == Message.UserRole) is not { } question)
        {
            return JobOutcome.Completed;
        }

        var answer = conversation.Messages.FirstOrDefault(message => message.Role == Message.AssistantRole)?.Content;
        var chatModel = await context.Assistants.Where(assistant => assistant.Id == conversation.AssistantId).Select(assistant => assistant.ChatModel).FirstOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        var title = await TitleAsync(chatModel, payload, question.Content, answer, cancellationToken).ConfigureAwait(false) ?? Fallback(question.Content);
        if (conversation.SetAutomaticTitle(title))
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return JobOutcome.Completed;
    }

    /// <summary>The first words of the question, at most the longest title.</summary>
    public static string Fallback(string question)
    {
        ArgumentNullException.ThrowIfNull(question);
        var words = question.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var title = string.Join(' ', words.Take(FallbackWords));
        if (title.Length > MaximumLength)
        {
            title = title[..MaximumLength].TrimEnd();
        }

        return words.Length > FallbackWords || title.Length < string.Join(' ', words).Length ? title + "…" : title;
    }

    /// <summary>The model's answer made a title: one line, without quotes or a closing stop, at most the longest title; null when nothing is left.</summary>
    public static string? Clean(string? text)
    {
        var line = Unquoted(text?.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? string.Empty);
        if (line.StartsWith("Title:", StringComparison.OrdinalIgnoreCase))
        {
            line = Unquoted(line[6..]);
        }

        line = line.TrimEnd('.', '!', ':').TrimEnd();
        return line.Length == 0 ? null : line.Length > MaximumLength ? line[..MaximumLength].TrimEnd() : line;
    }

    private static string Unquoted(string text) => text.Trim().Trim('"', '\'', '“', '”', '*', '#').Trim();

    private async Task<string?> TitleAsync(string? chatModel, ConversationTitleJob payload, string question, string? answer, CancellationToken cancellationToken)
    {
        if (!ModelRef.TryParse(chatModel, out var model))
        {
            return null;
        }

        try
        {
            var client = await models.InWorkspace(payload.Workspace).GetChatClientAsync(model, new ModelUse(Feature, payload.Conversation.ToString()) { Lane = ModelLane.Background }, cancellationToken).ConfigureAwait(false);
            var response = await client.GetResponseAsync(
                [
                    new ChatMessage(ChatRole.System, "You give conversations short titles. Answer with the title alone, at most eight words, in the language of the question."),
                    new ChatMessage(ChatRole.User, answer is null ? $"Question: {question}" : $"Question: {question}\nAnswer: {answer}"),
                ],
                new ChatOptions { MaxOutputTokens = 32, Temperature = 0.2f },
                cancellationToken).ConfigureAwait(false);
            return Clean(response.Text);
        }
        catch (Exception exception) when (exception is ModelResolutionException or PortException or HttpRequestException)
        {
            return null;
        }
    }
}
