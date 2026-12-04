using PrismRag.Abstractions.Messaging;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Contracts;

/// <summary>The stable codes of the completion errors.</summary>
public static class CompletionErrors
{
    /// <summary>A field of the request is wrong; <c>errors</c> names it.</summary>
    public const string Invalid = "completion.invalid";

    /// <summary>The conversation is answering a question already; wait for it, or cancel it.</summary>
    public const string InProgress = "completion.in_progress";

    /// <summary>No answer of the conversation is running, or its events are no longer kept, to resume or cancel.</summary>
    public const string NotRunning = "completion.not_running";

    /// <summary>The answer was cancelled; nothing of it was stored.</summary>
    public const string Cancelled = "completion.cancelled";

    /// <summary>The model failed while it answered.</summary>
    public const string ModelFailed = "completion.model_failed";

    /// <summary>Attachments arrive with Phase 5.</summary>
    public const string AttachmentsUnsupported = "completion.attachments_unsupported";

    /// <summary>An attachment the question names is not the caller's, for this assistant (FR-CHAT-013).</summary>
    public const string AttachmentNotFound = "completion.attachment_not_found";

    /// <summary>An attached file is empty, too large, or of a format no parser reads.</summary>
    public const string AttachmentUnreadable = "completion.attachment_unreadable";
}

/// <summary>The names of the chat completion events (product document 05, section 4.1).</summary>
public static class CompletionEvents
{
    /// <summary>The version of the events' data, which every event carries as <c>schemaVersion</c>.</summary>
    public const int SchemaVersion = 1;

    /// <summary>The answer started: the conversation, the message id and the mode.</summary>
    public const string Started = "message.started";

    /// <summary>Retrieval finished: the query, the counts and the documents.</summary>
    public const string RetrievalCompleted = "retrieval.completed";

    /// <summary>A step of an agentic answer, in words a person reads (FR-RET-053).</summary>
    public const string Progress = "progress";

    /// <summary>Reasoning text of the model.</summary>
    public const string ReasoningDelta = "reasoning.delta";

    /// <summary>Answer text.</summary>
    public const string ContentDelta = "content.delta";

    /// <summary>The answer's cited spans and the sources they cite.</summary>
    public const string Citations = "citations";

    /// <summary>The tokens the answer took.</summary>
    public const string Usage = "usage";

    /// <summary>The answer is stored: the finish reason and the full message.</summary>
    public const string Completed = "message.completed";

    /// <summary>The follow-up questions suggested after an answer, when the assistant suggests them (FR-CHAT-017).</summary>
    public const string RelatedQuestions = "related.questions";

    /// <summary>The answer failed: the problem.</summary>
    public const string Error = "error";
}

/// <summary>A question to an assistant (FR-CHAT-005…011, 014).</summary>
/// <param name="Question">The question; for a regeneration, none, which asks the last question again.</param>
public sealed record CompletionRequest(string? Question = null)
{
    /// <summary>The conversation to continue; a new one when none is given.</summary>
    public ConversationId? Conversation { get; init; }

    /// <summary>The values of the system prompt's variables.</summary>
    public IReadOnlyDictionary<string, string>? Variables { get; init; }

    /// <summary>Whether the answer is streamed as server-sent events (the default) or answered as JSON when it is complete.</summary>
    public bool Stream { get; init; } = true;

    /// <summary>
    /// Whether the answer replaces the conversation's last exchange: without a question it asks the last question again
    /// (regenerate); with one it asks the new question in its place (edit and resend).
    /// </summary>
    public bool ReplaceLast { get; init; }

    /// <summary><c>naive</c>, the default, or <c>agentic</c> (FR-CHAT-011).</summary>
    public string? Mode { get; init; }

    /// <summary>The effort level of an agentic answer: <c>low</c>, <c>medium</c>, <c>high</c> or <c>ultra</c>; the assistant's when not given (FR-RET-051).</summary>
    public string? Effort { get; init; }

    /// <summary>The ids of files attached to the conversation for this question (FR-CHAT-013), uploaded to the assistant before.</summary>
    public IReadOnlyList<string>? Attachments { get; init; }

    /// <summary>
    /// The history of a new conversation that is not stored, as a client that keeps its own history sends it (the
    /// OpenAI-compatible API); ignored when <see cref="Conversation"/> names a stored one.
    /// </summary>
    public IReadOnlyList<CompletionHistoryMessage>? History { get; init; }

    /// <summary>Values that replace the assistant's generation settings for this answer.</summary>
    public GenerationOverrides? Generation { get; init; }

    /// <summary>Whether the exchange is stored, as it is by default; a client that keeps its own history may ask it not to be.</summary>
    public bool Store { get; init; } = true;

    /// <summary>Whether the web is searched for this question as well, when the assistant has a web search (FR-CHAT-012).</summary>
    public bool WebSearch { get; init; }

    /// <summary>The chat model that answers this question in place of the assistant's, <c>model@instance@provider</c>, as a side-by-side comparison asks (FR-CHAT-018).</summary>
    public string? ChatModel { get; init; }
}

/// <summary>A message of a history a client sends with its question.</summary>
/// <param name="Role"><c>user</c> or <c>assistant</c>.</param>
/// <param name="Content">What was said.</param>
public sealed record CompletionHistoryMessage(string Role, string Content);

/// <summary>Values that replace an assistant's generation settings for one answer; a value left out keeps the assistant's.</summary>
/// <param name="Temperature">From 0 to 2.</param>
/// <param name="TopP">From 0 to 1.</param>
/// <param name="PresencePenalty">From −2 to 2.</param>
/// <param name="FrequencyPenalty">From −2 to 2.</param>
/// <param name="MaxOutputTokens">At least 1, and at most the assistant's own.</param>
public sealed record GenerationOverrides(double? Temperature = null, double? TopP = null, double? PresencePenalty = null, double? FrequencyPenalty = null, int? MaxOutputTokens = null);

/// <summary>An assistant as a client that lists what it may chat with sees it.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it is for.</param>
/// <param name="CreatedAt">When it was created.</param>
public sealed record AssistantSummary(AssistantId Id, string Name, string? Description, DateTimeOffset CreatedAt);

/// <summary>One event of an answer being given.</summary>
/// <param name="Id">Its id, which a reconnecting client sends back.</param>
/// <param name="Name">Its name, one of <see cref="CompletionEvents"/>.</param>
/// <param name="Data">Its data.</param>
public sealed record CompletionStreamItem(string Id, string Name, CompletionEvent Data);

/// <summary>An answer being given: its conversation, the id it is stored under, its events, and how it ended.</summary>
public interface ICompletionStream
{
    /// <summary>The conversation.</summary>
    ConversationId Conversation { get; }

    /// <summary>The id the answer is stored under.</summary>
    Guid Message { get; }

    /// <summary>How the answer ended: the exchange, or the problem.</summary>
    Task<Result<CompletionResponse>> Finished { get; }

    /// <summary>The events from the first, then each as it comes, until the answer ends or the reader leaves.</summary>
    IAsyncEnumerable<CompletionStreamItem> ReadAsync(CancellationToken cancellationToken);
}

/// <summary>
/// The completions of assistants for the hosts' other surfaces (ADR-017: the OpenAI-compatible API): an answer is
/// started as the completion route starts it, in the workspace and as the user of the request, and the user's own
/// assistants are listed.
/// </summary>
public interface IAssistantCompletionService
{
    /// <summary>Starts an answer of the caller's assistant, or says why not before its first event.</summary>
    Task<Result<ICompletionStream>> StartAsync(WorkspaceId workspace, AssistantId assistant, CompletionRequest request, CancellationToken cancellationToken);

    /// <summary>The caller's assistants, by name.</summary>
    Task<IReadOnlyList<AssistantSummary>> ListAssistantsAsync(CancellationToken cancellationToken);
}

/// <summary>Cancels the answer a conversation is giving.</summary>
/// <param name="Conversation">The conversation.</param>
public sealed record CancelCompletionRequest(ConversationId Conversation);

/// <summary>The tokens an answer took.</summary>
/// <param name="InputTokens">The tokens sent to the model.</param>
/// <param name="OutputTokens">The tokens it answered with.</param>
/// <param name="CachedTokens">The input tokens the provider read from its cache.</param>
/// <param name="ReasoningTokens">The output tokens it spent on reasoning.</param>
public sealed record CompletionUsage(long InputTokens, long OutputTokens, long CachedTokens = 0, long ReasoningTokens = 0);

/// <summary>A document the knowledge of an answer came from, with how many of its passages were given.</summary>
/// <param name="Document">The document.</param>
/// <param name="Name">Its name.</param>
/// <param name="Passages">Its passages among the sources.</param>
public sealed record CompletionDocument(DocumentId Document, string Name, int Passages);

/// <summary>
/// The data of one completion event. Every event carries <see cref="SchemaVersion"/>; the other fields are those its
/// name gives in <see cref="CompletionEvents"/>, and null otherwise.
/// </summary>
public sealed record CompletionEvent
{
    /// <summary>The version of the events' data.</summary>
    public int SchemaVersion { get; init; } = CompletionEvents.SchemaVersion;

    /// <summary>The conversation (<c>message.started</c>).</summary>
    public ConversationId? Conversation { get; init; }

    /// <summary>The id the answer is stored under (<c>message.started</c>).</summary>
    public Guid? Message { get; init; }

    /// <summary>How the answer is made, <c>naive</c> (<c>message.started</c>).</summary>
    public string? Mode { get; init; }

    /// <summary>The effort level of an agentic answer.</summary>
    public string? Effort { get; init; }

    /// <summary>The text of a delta.</summary>
    public string? Text { get; init; }

    /// <summary>The query retrieval ran (<c>retrieval.completed</c>).</summary>
    public string? Query { get; init; }

    /// <summary>The passages retrieval ranked (<c>retrieval.completed</c>).</summary>
    public int? Retrieved { get; init; }

    /// <summary>The passages the model was given (<c>retrieval.completed</c>).</summary>
    public int? Supplied { get; init; }

    /// <summary>The passages that matched before paging (<c>retrieval.completed</c>).</summary>
    public int? Total { get; init; }

    /// <summary>The documents of the passages given (<c>retrieval.completed</c>).</summary>
    public IReadOnlyList<CompletionDocument>? Documents { get; init; }

    /// <summary>The result of the query a question about a table was answered with (<c>retrieval.completed</c>; FR-RET-040).</summary>
    public SqlTable? Table { get; init; }

    /// <summary>Why a question about a table was retrieved for instead (<c>retrieval.completed</c>).</summary>
    public string? Note { get; init; }

    /// <summary>The cited spans (<c>citations</c>).</summary>
    public IReadOnlyList<CitationSpan>? Citations { get; init; }

    /// <summary>The sources the spans cite (<c>citations</c>).</summary>
    public IReadOnlyList<SourceRef>? References { get; init; }

    /// <summary>The tokens the answer took (<c>usage</c>).</summary>
    public CompletionUsage? Usage { get; init; }

    /// <summary>Why the model stopped (<c>message.completed</c>).</summary>
    public string? FinishReason { get; init; }

    /// <summary>The stored answer (<c>message.completed</c>).</summary>
    public MessageDto? Answer { get; init; }

    /// <summary>The follow-up questions suggested after the answer (<c>related.questions</c>; FR-CHAT-017).</summary>
    public IReadOnlyList<string>? Questions { get; init; }

    /// <summary>The code of the problem (<c>error</c>).</summary>
    public string? Code { get; init; }

    /// <summary>What went wrong (<c>error</c>).</summary>
    public string? Detail { get; init; }
}

/// <summary>A completed answer, when it was not streamed.</summary>
/// <param name="Conversation">The conversation.</param>
/// <param name="Question">The stored question.</param>
/// <param name="Answer">The stored answer, with its citations and references.</param>
public sealed record CompletionResponse(ConversationDto Conversation, MessageDto Question, MessageDto Answer);

/// <summary>An answer was stored (integration event <c>conversations.message_completed</c>), for usage, analytics and webhooks.</summary>
/// <param name="Workspace">The workspace.</param>
/// <param name="Assistant">The assistant.</param>
/// <param name="Conversation">The conversation.</param>
/// <param name="Message">The answer.</param>
/// <param name="User">Who asked.</param>
/// <param name="Usage">The tokens it took.</param>
/// <param name="FinishReason">Why the model stopped.</param>
public sealed record MessageCompleted(WorkspaceId Workspace, AssistantId Assistant, ConversationId Conversation, Guid Message, UserId User, MessageUsage? Usage, string? FinishReason) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "conversations.message_completed";
}

/// <summary>Feedback was given on an answer: a rating of 1 or -1, and a comment if any (FR-API-040, <c>message.feedback</c>).</summary>
/// <param name="Workspace">The conversation's workspace.</param>
/// <param name="Assistant">The assistant that answered.</param>
/// <param name="Conversation">The conversation.</param>
/// <param name="Message">The answer.</param>
/// <param name="User">Whose conversation it is.</param>
/// <param name="Rating">1 for helpful, -1 for not.</param>
/// <param name="Comment">The comment, if any.</param>
public sealed record MessageFeedbackGiven(WorkspaceId Workspace, AssistantId Assistant, ConversationId Conversation, Guid Message, UserId User, int Rating, string? Comment) : IIntegrationEventPayload
{
    /// <inheritdoc />
    public static string EventType => "conversations.message_feedback";
}

/// <summary>A file attached to a conversation of an assistant (FR-CHAT-013).</summary>
/// <param name="Id">Its id, which a question names in <c>attachments</c>.</param>
/// <param name="Name">Its file name.</param>
/// <param name="MediaType">Its media type.</param>
/// <param name="SizeBytes">Its size.</param>
/// <param name="Kind"><c>document</c>, whose text was read, or <c>image</c>.</param>
/// <param name="CreatedAt">When it was attached.</param>
public sealed record ChatAttachmentDto(Guid Id, string Name, string MediaType, long SizeBytes, string Kind, DateTimeOffset CreatedAt);
