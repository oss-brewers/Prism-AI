using PrismRag.Conversations.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Domain;

/// <summary>An answer of a conversation was stored.</summary>
/// <summary>Feedback was given on an answer (FR-API-040): its rating and comment.</summary>
internal sealed record AnswerFeedbackGiven(WorkspaceId Workspace, AssistantId Assistant, ConversationId Conversation, Guid Message, UserId User, int Rating, string? Comment, DateTimeOffset OccurredAt) : IDomainEvent;

internal sealed record ExchangeCompleted(WorkspaceId Workspace, AssistantId Assistant, ConversationId Conversation, Guid Message, UserId User, MessageUsage? Usage, string? FinishReason, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>
/// A message of a conversation (design document 02, section 4.6): a user's question or an assistant's answer, numbered
/// in the order it was added. A message is never changed, only deleted with the rest of its exchange; an answer's
/// feedback is the one thing set on it later.
/// </summary>
internal sealed class Message : IWorkspaceOwned
{
    public const string UserRole = "user";

    public const string AssistantRole = "assistant";

    private Message()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public ConversationId ConversationId { get; private set; }

    public int Seq { get; private set; }

    public string Role { get; private set; } = UserRole;

    public string Content { get; private set; } = string.Empty;

    public string? Reasoning { get; private set; }

    public string? Mode { get; private set; }

    public MessageUsage? Usage { get; private set; }

    public string? FinishReason { get; private set; }

    public IReadOnlyList<CitationSpan> Citations { get; private set; } = [];

    public IReadOnlyList<SourceRef> References { get; private set; } = [];

    public MessageFeedback? Feedback { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public static Message Of(Guid id, Conversation conversation, int seq, string role, string content, DateTimeOffset at) => new()
    {
        Id = id,
        WorkspaceId = conversation.WorkspaceId,
        ConversationId = conversation.Id,
        Seq = seq,
        Role = role,
        Content = content,
        CreatedAt = at,
    };

    public Message WithAnswer(string? reasoning, string? mode, MessageUsage? usage, string? finishReason, IReadOnlyList<CitationSpan> citations, IReadOnlyList<SourceRef> references)
    {
        Reasoning = reasoning;
        Mode = mode;
        Usage = usage;
        FinishReason = finishReason;
        Citations = citations;
        References = references;
        return this;
    }

    public void SetFeedback(MessageFeedback? feedback) => Feedback = feedback;
}

/// <summary>
/// A conversation with an assistant (design document 02, section 4.6; FR-CHAT-014, 015): its title, which a model gives
/// it after its first exchange unless the user named it, and its messages, which alternate from a user's question to an
/// assistant's answer. It is its creator's alone.
/// </summary>
internal sealed class Conversation : AggregateRoot<ConversationId>, IWorkspaceOwned
{
    public const int MaximumTitleLength = 256;

    public const int MaximumContentLength = 200_000;

    public const int MaximumCommentLength = 2000;

    public const int MaximumExternalUserLength = 200;

    /// <summary>The title of a conversation that has none yet.</summary>
    public const string Untitled = "New conversation";

    private readonly List<Message> _messages = [];

    private Conversation(ConversationId id)
        : base(id)
    {
    }

    private Conversation()
        : base(default)
    {
    }

    public WorkspaceId WorkspaceId { get; private set; }

    public AssistantId AssistantId { get; private set; }

    public UserId OwnerUserId { get; private set; }

    public string Title { get; private set; } = Untitled;

    /// <summary>Whether the user named the conversation, which the automatic title never overrides.</summary>
    public bool TitledByUser { get; private set; }

    /// <summary>Whether the conversation was given its automatic title.</summary>
    public bool TitledAutomatically { get; private set; }

    /// <summary>What the conversation keeps between turns for its assistant, such as the variables it was given.</summary>
    public Dictionary<string, string> SessionState { get; private set; } = new(StringComparer.Ordinal);

    public int MessageCount { get; private set; }

    /// <summary>The number the next message takes.</summary>
    public int NextSeq { get; private set; } = 1;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset? LastMessageAt { get; private set; }

    /// <summary>
    /// Whom a conversation of a published assistant is for, when no member asks (FR-CHAT-019): <c>embed:{token}:{visitor}</c>
    /// for a visitor of a page that embeds it. Its owner's own lists leave it out; null for a member's conversation.
    /// </summary>
    public string? ExternalUser { get; private set; }

    /// <summary>The messages that were loaded with the conversation, in order.</summary>
    public IReadOnlyList<Message> Messages => _messages;

    public static Result<Conversation> Start(ConversationId id, WorkspaceId workspace, AssistantId assistant, UserId owner, string? title, DateTimeOffset now)
    {
        var conversation = new Conversation(id) { WorkspaceId = workspace, AssistantId = assistant, OwnerUserId = owner, CreatedAt = Stored(now) };
        if (title is not null)
        {
            var renamed = conversation.Rename(title);
            if (renamed.IsFailure)
            {
                return renamed.Error;
            }
        }

        return conversation;
    }

    /// <summary>Marks the conversation as one of a visitor's, kept apart from its owner's own.</summary>
    public void External(string? externalUser) => ExternalUser = externalUser;

    /// <summary>Adds a user's question; the one before it must have been answered.</summary>
    public Result<Message> AppendUser(Guid id, string content, DateTimeOffset now)
    {
        if (_messages.Count > 0 && _messages[^1].Role == Message.UserRole)
        {
            return Error.Conflict(ConversationsErrors.ConversationInvalid, "The last question has no answer yet.");
        }

        return Append(id, Message.UserRole, content, now);
    }

    /// <summary>Adds an assistant's answer to the question before it.</summary>
    public Result<Message> AppendAssistant(Guid id, string content, string? reasoning, string? mode, MessageUsage? usage, string? finishReason, IReadOnlyList<CitationSpan> citations, IReadOnlyList<SourceRef> references, DateTimeOffset now)
    {
        if (_messages.Count == 0 || _messages[^1].Role != Message.UserRole)
        {
            return Error.Conflict(ConversationsErrors.ConversationInvalid, "An answer follows a question.");
        }

        var appended = Append(id, Message.AssistantRole, content, now);
        return appended.IsFailure ? appended : appended.Value.WithAnswer(reasoning, mode, usage, finishReason, citations, references);
    }

    /// <summary>Whether the conversation has had exactly one exchange, after which it is given its automatic title.</summary>
    public bool HasFirstExchange => _messages.Count(message => message.Role == Message.AssistantRole) == 1 && !TitledAutomatically && !TitledByUser;

    /// <summary>Removes the exchange a message belongs to: a question and its answer, whichever of the two is named.</summary>
    public Result<IReadOnlyList<Message>> DeleteExchange(Guid message)
    {
        var index = _messages.FindIndex(found => found.Id == message);
        if (index < 0)
        {
            return Error.NotFound(ConversationsErrors.MessageNotFound, "There is no such message in the conversation.");
        }

        var start = _messages[index].Role == Message.UserRole ? index : Math.Max(0, index - 1);
        var count = start + 1 < _messages.Count && _messages[start].Role == Message.UserRole && _messages[start + 1].Role == Message.AssistantRole ? 2 : 1;
        var removed = _messages.GetRange(start, count);
        _messages.RemoveRange(start, count);
        MessageCount = Math.Max(0, MessageCount - count);
        return removed;
    }

    /// <summary>Names the conversation; a name the user gave stays.</summary>
    public Result Rename(string title)
    {
        var trimmed = title?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > MaximumTitleLength)
        {
            return new ValidationError([new("title", $"Give the conversation a title of at most {MaximumTitleLength} characters.")], ConversationsErrors.ConversationInvalid);
        }

        Title = trimmed;
        TitledByUser = true;
        return Result.Success();
    }

    /// <summary>Gives the conversation its automatic title, unless the user named it; false when it did nothing.</summary>
    public bool SetAutomaticTitle(string title)
    {
        var trimmed = title.Trim();
        if (TitledByUser || TitledAutomatically || trimmed.Length == 0)
        {
            return false;
        }

        Title = trimmed.Length > MaximumTitleLength ? trimmed[..MaximumTitleLength] : trimmed;
        TitledAutomatically = true;
        return true;
    }

    /// <summary>Records that an answer was stored, for the event <c>conversations.message_completed</c>.</summary>
    public void Completed(Message answer, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(answer);
        AddDomainEvent(new ExchangeCompleted(WorkspaceId, AssistantId, Id, answer.Id, OwnerUserId, answer.Usage, answer.FinishReason, now));
    }

    /// <summary>Records what the user thought of an answer; null takes it back.</summary>
    public Result SetFeedback(Guid message, MessageFeedback? feedback, DateTimeOffset now = default)
    {
        if (_messages.FirstOrDefault(found => found.Id == message) is not { } answer)
        {
            return Error.NotFound(ConversationsErrors.MessageNotFound, "There is no such message in the conversation.");
        }

        if (answer.Role != Message.AssistantRole)
        {
            return new ValidationError([new("message", "Feedback is on an answer.")], ConversationsErrors.ConversationInvalid);
        }

        if (feedback is not null && (feedback.Rating is not (1 or -1) || feedback.Comment is { Length: > MaximumCommentLength }))
        {
            return new ValidationError([new("rating", $"The rating is 1 or -1, with a comment of at most {MaximumCommentLength} characters.")], ConversationsErrors.ConversationInvalid);
        }

        var given = feedback is null ? null : feedback with { Comment = string.IsNullOrWhiteSpace(feedback.Comment) ? null : feedback.Comment.Trim() };
        answer.SetFeedback(given);
        if (given is not null)
        {
            AddDomainEvent(new AnswerFeedbackGiven(WorkspaceId, AssistantId, Id, answer.Id, OwnerUserId, given.Rating, given.Comment, now));
        }

        return Result.Success();
    }

    private Result<Message> Append(Guid id, string role, string content, DateTimeOffset now)
    {
        if (string.IsNullOrWhiteSpace(content) || content.Length > MaximumContentLength)
        {
            return new ValidationError([new("content", $"A message has 1 to {MaximumContentLength} characters.")], ConversationsErrors.ConversationInvalid);
        }

        var at = Stored(now);
        var message = Message.Of(id, this, NextSeq, role, content, at);
        _messages.Add(message);
        NextSeq++;
        MessageCount++;
        LastMessageAt = at;
        return message;
    }

    // PostgreSQL keeps a time to the microsecond, so that what a change answers equals what is read back later.
    private static DateTimeOffset Stored(DateTimeOffset time) => new(time.Ticks - (time.Ticks % 10), time.Offset);
}
