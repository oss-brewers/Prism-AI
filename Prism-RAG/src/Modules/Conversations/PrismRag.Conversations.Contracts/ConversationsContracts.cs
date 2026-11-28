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
/// <param name="TextToSpeech">Whether answers are read aloud (Phase 5).</param>
public sealed record AssistantFeatures(bool Citations = true, bool MultiTurn = false, bool KeywordAnalysis = false, bool TextToSpeech = false);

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
    DateTimeOffset UpdatedAt);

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
}

/// <summary>A copy of an assistant with all its settings.</summary>
/// <param name="Name">The copy's name; the original's with <c> (copy)</c> when not given.</param>
public sealed record DuplicateAssistantRequest(string? Name = null);
