using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Contracts;

/// <summary>The stable codes of the Conversations module's errors.</summary>
public static class ConversationsErrors
{
    /// <summary>No such assistant, or the caller cannot see it: an assistant is private to its creator (FR-ID-023).</summary>
    public const string AssistantNotFound = "assistant.not_found";

    /// <summary>A field of an assistant is wrong; <c>errors</c> names it.</summary>
    public const string AssistantInvalid = "assistant.invalid";

    /// <summary>No such conversation of the assistant, or it is not the caller's.</summary>
    public const string ConversationNotFound = "conversation.not_found";

    /// <summary>A field of a conversation or a message is wrong; <c>errors</c> names it.</summary>
    public const string ConversationInvalid = "conversation.invalid";

    /// <summary>No such message in the conversation.</summary>
    public const string MessageNotFound = "message.not_found";

    /// <summary>An avatar that is not a PNG, JPEG or WebP image of at most 4 MB.</summary>
    public const string AvatarInvalid = "assistant.avatar_invalid";

    /// <summary>The assistant has no avatar.</summary>
    public const string AvatarNotFound = "assistant.avatar_not_found";

    /// <summary>No public assistant has this id, or the embed token does not open it (FR-CHAT-019).</summary>
    public const string NotPublic = "assistant.not_public";

    /// <summary>A visitor of a public assistant sent no visitor id of their own.</summary>
    public const string VisitorMissing = "assistant.visitor_missing";
}

/// <summary>The kinds of resource of the Conversations module, by which a route asks for its permission.</summary>
public static class ConversationsResources
{
    /// <summary>An assistant, named by the route value <see cref="AssistantRouteValue"/>.</summary>
    public const string Assistant = "assistant";

    /// <summary>The route value that names an assistant.</summary>
    public const string AssistantRouteValue = "assistantId";
}

/// <summary>
/// How a model generates (FR-CHAT-002): a preset, <c>precise</c>, <c>balanced</c> or <c>creative</c>, with the values
/// it stands for; or <c>manual</c> with the values given.
/// </summary>
/// <param name="Preset"><c>precise</c>, <c>balanced</c>, <c>creative</c> or <c>manual</c>.</param>
/// <param name="Temperature">From 0 to 2.</param>
/// <param name="TopP">From 0 to 1.</param>
/// <param name="PresencePenalty">From −2 to 2.</param>
/// <param name="FrequencyPenalty">From −2 to 2.</param>
/// <param name="MaxOutputTokens">From 1 to 1,000,000.</param>
public sealed record GenerationSettings(string Preset, double Temperature, double TopP, double PresencePenalty, double FrequencyPenalty, int MaxOutputTokens);

/// <summary>A variable of the system prompt, written <c>{key}</c> in it and supplied with each request (FR-CHAT-003).</summary>
/// <param name="Key">Its key: a letter or an underscore, then letters, digits or underscores; not <c>knowledge</c>.</param>
/// <param name="Optional">Whether a request may leave it out; a required one left out is refused.</param>
public sealed record PromptVariable(string Key, bool Optional);

/// <summary>What an assistant does beside answering.</summary>
/// <param name="Citations">Whether answers carry citations (FR-CHAT-007).</param>
/// <param name="MultiTurn">Whether a follow-up question is rewritten with the conversation before retrieval (Phase 5).</param>
/// <param name="KeywordAnalysis">Whether the model adds key terms to the retrieval (Phase 5).</param>
/// <param name="TextToSpeech">Whether answers can be read aloud, with the workspace's text-to-speech model (FR-CHAT-016).</param>
/// <param name="RelatedQuestions">Whether three follow-up questions are suggested after an answer (FR-CHAT-017).</param>
public sealed record AssistantFeatures(bool Citations = true, bool MultiTurn = false, bool KeywordAnalysis = false, bool TextToSpeech = false, bool RelatedQuestions = false);

/// <summary>An assistant as the API shows it (FR-CHAT-001).</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it is for.</param>
/// <param name="ChatModel">Its chat model, <c>model@instance@provider</c>.</param>
/// <param name="Generation">How the model generates.</param>
/// <param name="Greeting">What it opens a conversation with.</param>
/// <param name="Datasets">The datasets it answers from, of one embedding model; none for a plain model chat (FR-CHAT-020).</param>
/// <param name="SystemPrompt">Its system prompt, with <c>{knowledge}</c> where the retrieved passages go.</param>
/// <param name="Variables">The variables of the system prompt.</param>
/// <param name="Retrieval">How it retrieves (FR-CHAT-004).</param>
/// <param name="EmptyResponse">What it answers when retrieval finds nothing; the model answers without context when null (FR-CHAT-005).</param>
/// <param name="Features">What it does beside answering.</param>
/// <param name="OwnerUserId">Its creator, the only one who sees it.</param>
/// <param name="Warnings">What looks wrong but is allowed, such as a system prompt without <c>{knowledge}</c> for an assistant with datasets.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="UpdatedAt">When it last changed.</param>
/// <param name="HasAvatar">Whether it has an avatar, which <c>GET /assistants/{id}/avatar</c> serves.</param>
public sealed record AssistantDto(
    AssistantId Id,
    string Name,
    string? Description,
    string ChatModel,
    GenerationSettings Generation,
    string? Greeting,
    IReadOnlyList<DatasetId> Datasets,
    string SystemPrompt,
    IReadOnlyList<PromptVariable> Variables,
    RetrievalSettings Retrieval,
    string? EmptyResponse,
    AssistantFeatures Features,
    UserId OwnerUserId,
    IReadOnlyList<string> Warnings,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    bool HasAvatar)
{
    /// <summary>How it answers in the agentic mode (FR-RET-050, FR-RET-051).</summary>
    public AgenticSettings Agentic { get; init; } = new();

    /// <summary>Whether it has an agentic template of its own rather than the shipped one (FR-RET-052).</summary>
    public bool HasCustomAgenticTemplate { get; init; }

    /// <summary>The web search a message may turn on (FR-CHAT-012); null when it has none, and a client hides the toggle.</summary>
    public AssistantWebSearchDto? WebSearch { get; init; }
}

/// <summary>An assistant's web search (FR-CHAT-012, FR-RET-041).</summary>
/// <param name="Provider">The web search provider, by its plugin id, such as <c>searxng</c> or <c>brave</c>.</param>
/// <param name="MaxResults">The most results a message is given, 1 to 10.</param>
/// <param name="HasApiKey">Whether a key is kept for the provider; the key itself is never shown.</param>
public sealed record AssistantWebSearchDto(string Provider, int MaxResults, bool HasApiKey);

/// <summary>An assistant's web search to keep.</summary>
/// <param name="Provider">The web search provider, by its plugin id.</param>
/// <param name="MaxResults">The most results a message is given, 1 to 10.</param>
public sealed record WebSearchSettings(string Provider, int MaxResults = 5)
{
    /// <summary>The provider's key, kept in the secret store; the one kept is kept when left out and the provider is the same.</summary>
    public string? ApiKey { get; init; }
}

/// <summary>A web search provider an assistant may use.</summary>
/// <param name="Id">Its plugin id.</param>
/// <param name="DisplayName">Its name.</param>
/// <param name="RequiresApiKey">Whether it needs a key.</param>
public sealed record WebSearchProviderDto(string Id, string DisplayName, bool RequiresApiKey);

/// <summary>How an assistant answers in the agentic mode.</summary>
public sealed record AgenticSettings
{
    /// <summary>The model that investigates and answers, <c>model@instance@provider</c>; the assistant's chat model when not given.</summary>
    public string? Model { get; init; }

    /// <summary>The effort level of a message that names none: <c>low</c>, <c>medium</c>, <c>high</c> or <c>ultra</c>.</summary>
    public string Effort { get; init; } = "medium";
}

/// <summary>An assistant's agentic instruction template (FR-RET-052).</summary>
/// <param name="Template">The template the agentic mode uses.</param>
/// <param name="IsDefault">Whether it is the shipped template.</param>
public sealed record AgenticTemplateDto(string Template, bool IsDefault);

/// <summary>An agentic instruction template to keep.</summary>
/// <param name="Template">The template, at most 20,000 characters.</param>
public sealed record AgenticTemplateRequest(string Template);

/// <summary>An assistant to create, or its settings to replace; a field left out takes its default.</summary>
/// <param name="Name">Its name, at most 128 characters.</param>
public sealed record AssistantRequest(string Name)
{
    /// <summary>What it is for, at most 2,000 characters.</summary>
    public string? Description { get; init; }

    /// <summary>Its chat model; the workspace's default chat model when not given.</summary>
    public string? ChatModel { get; init; }

    /// <summary>A preset, <c>precise</c> by default, whose values the manual ones replace when the preset is <c>manual</c>.</summary>
    public string? Preset { get; init; }

    /// <summary>The temperature of a manual preset.</summary>
    public double? Temperature { get; init; }

    /// <summary>The top-p of a manual preset.</summary>
    public double? TopP { get; init; }

    /// <summary>The presence penalty of a manual preset.</summary>
    public double? PresencePenalty { get; init; }

    /// <summary>The frequency penalty of a manual preset.</summary>
    public double? FrequencyPenalty { get; init; }

    /// <summary>The most tokens an answer has, for any preset.</summary>
    public int? MaxOutputTokens { get; init; }

    /// <summary>What it opens a conversation with.</summary>
    public string? Greeting { get; init; }

    /// <summary>The datasets it answers from.</summary>
    public IReadOnlyList<DatasetId>? Datasets { get; init; }

    /// <summary>Its system prompt; the default one, with citation instructions, when not given.</summary>
    public string? SystemPrompt { get; init; }

    /// <summary>The variables of the system prompt.</summary>
    public IReadOnlyList<PromptVariable>? Variables { get; init; }

    /// <summary>How it retrieves; the defaults of design document 06, section 1.1, when not given.</summary>
    public RetrievalSettings? Retrieval { get; init; }

    /// <summary>What it answers when retrieval finds nothing.</summary>
    public string? EmptyResponse { get; init; }

    /// <summary>What it does beside answering.</summary>
    public AssistantFeatures? Features { get; init; }

    /// <summary>How it answers in the agentic mode; the defaults when not given.</summary>
    public AgenticSettings? Agentic { get; init; }

    /// <summary>The web search a message may turn on; none when not given.</summary>
    public WebSearchSettings? WebSearch { get; init; }
}

/// <summary>A copy of an assistant with all its settings.</summary>
/// <param name="Name">The copy's name; the original's with <c> (copy)</c> when not given.</param>
public sealed record DuplicateAssistantRequest(string? Name = null);

/// <summary>A conversation with an assistant, as a list shows it (FR-CHAT-014).</summary>
/// <param name="Id">Its id.</param>
/// <param name="Assistant">The assistant it is with.</param>
/// <param name="Title">Its title, a model's summary of its first exchange until the user renames it.</param>
/// <param name="MessageCount">How many messages it has.</param>
/// <param name="CreatedAt">When it was started.</param>
/// <param name="LastMessageAt">When its last message was added; null before the first.</param>
public sealed record ConversationDto(ConversationId Id, AssistantId Assistant, string Title, int MessageCount, DateTimeOffset CreatedAt, DateTimeOffset? LastMessageAt);

/// <summary>What a user thought of an answer.</summary>
/// <param name="Rating">1 for a good answer, −1 for a bad one.</param>
/// <param name="Comment">Why, at most 2,000 characters.</param>
public sealed record MessageFeedback(int Rating, string? Comment = null);

/// <summary>The tokens a message took.</summary>
/// <param name="InputTokens">The tokens sent to the model.</param>
/// <param name="OutputTokens">The tokens it answered with.</param>
public sealed record MessageUsage(long InputTokens, long OutputTokens);

/// <summary>A message of a conversation (FR-CHAT-015).</summary>
/// <param name="Id">Its id.</param>
/// <param name="Seq">Its place in the conversation, from 1; a deleted exchange leaves a gap.</param>
/// <param name="Role"><c>user</c> or <c>assistant</c>.</param>
/// <param name="Content">What was said, without citation markers.</param>
/// <param name="Reasoning">The model's reasoning, for an answer that has some.</param>
/// <param name="Mode">How the answer was made, such as <c>naive</c> or <c>agentic</c>.</param>
/// <param name="Usage">The tokens an answer took.</param>
/// <param name="FinishReason">Why the model stopped.</param>
/// <param name="Citations">The cited spans of an answer.</param>
/// <param name="References">The sources the spans cite (the message's references).</param>
/// <param name="Feedback">What the user thought of an answer.</param>
/// <param name="CreatedAt">When it was added.</param>
public sealed record MessageDto(
    Guid Id,
    int Seq,
    string Role,
    string Content,
    string? Reasoning,
    string? Mode,
    MessageUsage? Usage,
    string? FinishReason,
    IReadOnlyList<CitationSpan> Citations,
    IReadOnlyList<SourceRef> References,
    MessageFeedback? Feedback,
    DateTimeOffset CreatedAt);

/// <summary>A conversation with a page of its messages, oldest first.</summary>
/// <param name="Conversation">The conversation.</param>
/// <param name="Messages">The page of its messages.</param>
/// <param name="NextCursor">Where the next page starts; null after the last.</param>
public sealed record ConversationDetailDto(ConversationDto Conversation, IReadOnlyList<MessageDto> Messages, string? NextCursor);

/// <summary>A new conversation.</summary>
/// <param name="Title">Its title; it is given one after its first exchange when not.</param>
public sealed record CreateConversationRequest(string? Title = null);

/// <summary>A new title for a conversation, which the automatic title never replaces.</summary>
/// <param name="Title">The title, at most 256 characters.</param>
public sealed record RenameConversationRequest(string Title);

/// <summary>Conversations of an assistant to delete together.</summary>
/// <param name="Conversations">The conversations, at most 500; those that are not the caller's are left as they are.</param>
public sealed record DeleteConversationsRequest(IReadOnlyList<ConversationId> Conversations);

/// <summary>What a bulk deletion did.</summary>
/// <param name="Deleted">How many conversations it deleted.</param>
public sealed record DeleteConversationsResponse(int Deleted);

/// <summary>Whether an assistant's public page and widget are open to its embed tokens (FR-CHAT-019).</summary>
/// <param name="Public">Whether they are.</param>
public sealed record AssistantPublishSettingsDto(bool Public);

/// <summary>A request to issue an embed token for an assistant.</summary>
/// <param name="AllowedOrigins">The origins of the pages that embed it.</param>
/// <param name="ExpiresAt">When the token stops working.</param>
public sealed record IssueAssistantEmbedTokenRequest(IReadOnlyList<string> AllowedOrigins, DateTimeOffset ExpiresAt);

/// <summary>A public assistant as its page and widget show it.</summary>
/// <param name="Id">The assistant.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Greeting">What it says first.</param>
public sealed record PublicAssistantDto(AssistantId Id, string Name, string? Description, string? Greeting);

/// <summary>The header a visitor of a public assistant names themself by: an id the widget makes and keeps in the browser.</summary>
public static class PublicVisitors
{
    /// <summary>The header.</summary>
    public const string Header = "X-PrismRag-Visitor";

    /// <summary>The longest visitor id.</summary>
    public const int MaximumLength = 64;
}
