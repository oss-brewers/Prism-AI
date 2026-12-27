using System.Diagnostics.CodeAnalysis;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Memory.Contracts;

/// <summary>The stable codes of the Memory module's errors.</summary>
public static class MemoryErrors
{
    /// <summary>A memory does not exist or the caller cannot see it.</summary>
    public const string NotFound = "memory.not_found";

    /// <summary>An item of a memory does not exist.</summary>
    public const string ItemNotFound = "memory.item_not_found";

    /// <summary>A field of a request is out of its range; the message names it.</summary>
    public const string Invalid = "memory.invalid";

    /// <summary>The embedding model or the types of a memory that holds messages were to change (FR-MEM-003).</summary>
    public const string ConfigLocked = "memory.config_locked";
}

/// <summary>The kind of resource of the Memory module, as permissions name it.</summary>
public static class MemoryResources
{
    /// <summary>A memory.</summary>
    public const string Memory = "memory";

    /// <summary>The route value that names a memory.</summary>
    public const string RouteValue = "memoryId";
}

/// <summary>The types of memory (FR-MEM-002).</summary>
public static class MemoryTypes
{
    /// <summary>The messages, word for word; always kept.</summary>
    public const string Raw = "raw";

    /// <summary>Stable facts and preferences.</summary>
    public const string Semantic = "semantic";

    /// <summary>Events, with their time and context.</summary>
    public const string Episodic = "episodic";

    /// <summary>How things are done: steps and rules.</summary>
    public const string Procedural = "procedural";

    /// <summary>Every type, raw first.</summary>
    public static IReadOnlyList<string> All { get; } = [Raw, Semantic, Episodic, Procedural];

    /// <summary>The types extracted from the messages.</summary>
    public static IReadOnlyList<string> Extracted { get; } = [Semantic, Episodic, Procedural];
}

/// <summary>Whose items a search of a memory sees (FR-MEM-009).</summary>
public static class MemoryIsolations
{
    /// <summary>Every end user's items are recalled for all.</summary>
    public const string Shared = "shared";

    /// <summary>An end user's items are recalled for that end user only.</summary>
    public const string PerUser = "per_user";
}

/// <summary>The roles of a message written to a memory.</summary>
public static class MemoryRoles
{
    /// <summary>What the user said.</summary>
    public const string User = "user";

    /// <summary>What the assistant answered.</summary>
    public const string Assistant = "assistant";

    /// <summary>Every role.</summary>
    public static IReadOnlyList<string> All { get; } = [User, Assistant];
}

/// <summary>The prompts of the extraction of one type; a prompt left out is the type's default.</summary>
/// <param name="SystemPrompt">What the model is told it does.</param>
/// <param name="UserPrompt">The request with the messages, at <c>{messages}</c>.</param>
public sealed record MemoryPromptRequest(string? SystemPrompt = null, string? UserPrompt = null);

/// <summary>How items are extracted (FR-MEM-005).</summary>
public sealed record MemoryExtractionRequest
{
    /// <summary>The sampling temperature, from 0 to 1; 0 when left out.</summary>
    public double? Temperature { get; init; }

    /// <summary>The prompts of each extracted type that differ from its defaults.</summary>
    public IReadOnlyDictionary<string, MemoryPromptRequest>? Prompts { get; init; }
}

/// <summary>A memory as it is created or replaced (FR-MEM-001).</summary>
/// <param name="Name">Its name.</param>
public sealed record MemoryRequest(string Name)
{
    /// <summary>What it is for.</summary>
    public string? Description { get; init; }

    /// <summary>The embedding model, as <c>model@instance@provider</c>; the workspace's default when left out.</summary>
    public string? EmbeddingModel { get; init; }

    /// <summary>The chat model of the extraction; the workspace's default when left out.</summary>
    public string? ChatModel { get; init; }

    /// <summary>The types it keeps; raw and semantic when left out. Raw is always among them.</summary>
    public IReadOnlyList<string>? Types { get; init; }

    /// <summary>How many bytes it holds before the oldest are forgotten; the largest allowed when left out.</summary>
    public long? SizeLimitBytes { get; init; }

    /// <summary><c>shared</c>, the default, or <c>per_user</c>.</summary>
    public string? Isolation { get; init; }

    /// <summary>How items are extracted.</summary>
    public MemoryExtractionRequest? Extraction { get; init; }

    /// <summary><c>private</c> or <c>workspace</c>; a new memory's is private and a memory's own is kept when left out.</summary>
    public string? SharingScope { get; init; }
}

/// <summary>The prompts the extraction of one type uses.</summary>
/// <param name="SystemPrompt">What the model is told it does.</param>
/// <param name="UserPrompt">The request with the messages.</param>
/// <param name="Custom">Whether they differ from the type's defaults.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record MemoryPromptDto(string SystemPrompt, string UserPrompt, bool Custom);

/// <summary>How a memory's items are extracted.</summary>
/// <param name="Temperature">The sampling temperature.</param>
/// <param name="Prompts">The prompts of each extracted type, by type.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record MemoryExtractionDto(double Temperature, IReadOnlyDictionary<string, MemoryPromptDto> Prompts);

/// <summary>A memory.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it is for.</param>
/// <param name="EmbeddingModel">The embedding model.</param>
/// <param name="ChatModel">The chat model of the extraction; null for the workspace's default.</param>
/// <param name="Types">The types it keeps, raw first.</param>
/// <param name="SizeLimitBytes">How many bytes it holds before the oldest are forgotten.</param>
/// <param name="SizeBytes">How many it holds.</param>
/// <param name="ForgettingPolicy">How it makes room: <c>fifo</c>, the oldest first.</param>
/// <param name="Isolation"><c>shared</c> or <c>per_user</c>.</param>
/// <param name="Extraction">How items are extracted.</param>
/// <param name="SharingScope"><c>private</c> or <c>workspace</c>.</param>
/// <param name="OwnerUserId">Who created it.</param>
/// <param name="Locked">Whether it holds messages, which fixes its embedding model and types.</param>
/// <param name="Messages">How many raw messages it holds.</param>
/// <param name="Items">How many items it holds.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="UpdatedAt">When its settings last changed.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record MemoryDto(
    Guid Id,
    string Name,
    string? Description,
    string EmbeddingModel,
    string? ChatModel,
    IReadOnlyList<string> Types,
    long SizeLimitBytes,
    long SizeBytes,
    string ForgettingPolicy,
    string Isolation,
    MemoryExtractionDto Extraction,
    string SharingScope,
    UserId OwnerUserId,
    bool Locked,
    long Messages,
    long Items,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>A message to write to a memory (FR-MEM-006).</summary>
/// <param name="Role"><c>user</c> or <c>assistant</c>.</param>
/// <param name="Content">What was said.</param>
public sealed record MemoryMessageInput(string Role, string Content)
{
    /// <summary>The agent whose run said or heard it.</summary>
    public string? AgentId { get; init; }

    /// <summary>The session it was said in.</summary>
    public string? SessionId { get; init; }

    /// <summary>The end user it is about.</summary>
    public string? EndUser { get; init; }

    /// <summary>When it was said; now when left out.</summary>
    public DateTimeOffset? At { get; init; }
}

/// <summary>Messages to write to a memory.</summary>
/// <param name="Messages">The messages, in the order they were said.</param>
public sealed record WriteMemoryRequest(IReadOnlyList<MemoryMessageInput> Messages);

/// <summary>Messages written: they are kept at once, and their items are extracted in the background.</summary>
/// <param name="Memory">The memory.</param>
/// <param name="Messages">The ids of the messages, in order.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record MemoryWriteReceipt(Guid Memory, IReadOnlyList<Guid> Messages);

/// <summary>A raw message of a memory.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Seq">Its place among the memory's messages, from 1.</param>
/// <param name="Role">Who said it.</param>
/// <param name="Content">What was said.</param>
/// <param name="AgentId">The agent whose run said or heard it.</param>
/// <param name="SessionId">The session it was said in.</param>
/// <param name="EndUser">The end user it is about.</param>
/// <param name="At">When it was said.</param>
/// <param name="ExtractedAt">When its items were extracted; null while they wait.</param>
/// <param name="SizeBytes">How many bytes it counts for.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record MemoryMessageDto(Guid Id, long Seq, string Role, string Content, string? AgentId, string? SessionId, string? EndUser, DateTimeOffset At, DateTimeOffset? ExtractedAt, int SizeBytes);

/// <summary>An item of a memory (FR-MEM-008).</summary>
/// <param name="Id">Its id.</param>
/// <param name="Type"><c>semantic</c>, <c>episodic</c> or <c>procedural</c>.</param>
/// <param name="Content">What it says.</param>
/// <param name="SourceMessageIds">The messages it was extracted from.</param>
/// <param name="EndUser">The end user it is about.</param>
/// <param name="AgentId">The agent whose run it came from.</param>
/// <param name="SessionId">The session it came from.</param>
/// <param name="At">When what it says happened or was said.</param>
/// <param name="ValidFrom">From when it holds.</param>
/// <param name="ValidTo">Until when it holds.</param>
/// <param name="Forgotten">Whether it was forgotten, which keeps it out of every search.</param>
/// <param name="SizeBytes">How many bytes it counts for.</param>
/// <param name="CreatedAt">When it was extracted.</param>
/// <param name="UpdatedAt">When it last changed.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record MemoryItemDto(
    Guid Id,
    string Type,
    string Content,
    IReadOnlyList<Guid> SourceMessageIds,
    string? EndUser,
    string? AgentId,
    string? SessionId,
    DateTimeOffset At,
    DateTimeOffset? ValidFrom,
    DateTimeOffset? ValidTo,
    bool Forgotten,
    int SizeBytes,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt)
{
    /// <summary>How well it matched a search; null in a list.</summary>
    public double? Score { get; init; }
}

/// <summary>A person's edit of an item: a field left out is kept.</summary>
/// <param name="Content">What it says now.</param>
/// <param name="Forgotten">True to forget it, false to recall it again.</param>
public sealed record UpdateMemoryItemRequest(string? Content = null, bool? Forgotten = null);

/// <summary>A search of a memory's items from the API.</summary>
/// <param name="Query">What to look for.</param>
public sealed record MemorySearchRequest(string Query)
{
    /// <summary>The types to search; every type the memory keeps when left out.</summary>
    public IReadOnlyList<string>? Types { get; init; }

    /// <summary>Only what this agent's runs wrote.</summary>
    public string? AgentId { get; init; }

    /// <summary>Only what was written in this session.</summary>
    public string? SessionId { get; init; }

    /// <summary>Only what is about this end user.</summary>
    public string? EndUser { get; init; }

    /// <summary>Only what happened at or after this.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Only what happened at or before this.</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>How many to return, 1 to 50; 5 when left out.</summary>
    public int? TopN { get; init; }
}

/// <summary>Where an item came from: the messages it was extracted from that the memory still holds.</summary>
/// <param name="Item">The item.</param>
/// <param name="Messages">Its source messages, in order.</param>
/// <param name="Missing">How many of them were forgotten since.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record MemoryItemSourceDto(MemoryItemDto Item, IReadOnlyList<MemoryMessageDto> Messages, int Missing);

/// <summary>A search of memories (FR-MEM-007), as an agent or a node asks for one.</summary>
/// <param name="Memories">The memories to search.</param>
/// <param name="Text">What to look for.</param>
public sealed record MemoryQuery(IReadOnlyList<Guid> Memories, string Text)
{
    /// <summary>How many hits a search returns unless told otherwise (design document 06, section 17).</summary>
    public const int DefaultTopN = 5;

    /// <summary>The types to search; every type each memory keeps when left out.</summary>
    public IReadOnlyList<string>? Types { get; init; }

    /// <summary>Only what this agent's runs wrote.</summary>
    public string? AgentId { get; init; }

    /// <summary>Only what was written in this session.</summary>
    public string? SessionId { get; init; }

    /// <summary>
    /// The end user the search is for. A memory that keeps end users apart returns only this end user's items, or only
    /// items about no end user when it is null; a shared memory returns every end user's items unless
    /// <see cref="MatchEndUser"/> is set.
    /// </summary>
    public string? EndUser { get; init; }

    /// <summary>True to return only the items about <see cref="EndUser"/> from every memory, shared ones too.</summary>
    public bool MatchEndUser { get; init; }

    /// <summary>Only what happened at or after this.</summary>
    public DateTimeOffset? From { get; init; }

    /// <summary>Only what happened at or before this.</summary>
    public DateTimeOffset? To { get; init; }

    /// <summary>How many hits to return, the best first.</summary>
    public int TopN { get; init; } = DefaultTopN;
}

/// <summary>An item or a raw message a search of memories found.</summary>
/// <param name="Memory">The memory that holds it.</param>
/// <param name="Id">The item's or the message's id.</param>
/// <param name="Type">Its type; <c>raw</c> for a message.</param>
/// <param name="Content">What it says.</param>
/// <param name="Score">How well it matched.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record MemoryHit(Guid Memory, Guid Id, string Type, string Content, double Score)
{
    /// <summary>When what it says happened or was said.</summary>
    public DateTimeOffset? At { get; init; }

    /// <summary>The end user it is about.</summary>
    public string? EndUser { get; init; }
}

/// <summary>
/// The memories as agents and nodes use them (FR-MEM-006, FR-MEM-007): messages written return at once, their items are
/// extracted in the background; a search runs hybrid retrieval over items and raw messages that are not forgotten.
/// Both act in the current workspace, on memories it holds.
/// </summary>
public interface IMemoryService
{
    /// <summary>Keeps the messages and queues the extraction of their items.</summary>
    Task<Result<MemoryWriteReceipt>> WriteAsync(Guid memory, IReadOnlyList<MemoryMessageInput> messages, CancellationToken cancellationToken);

    /// <summary>The items and raw messages of the memories that best match the query, the best first.</summary>
    Task<Result<IReadOnlyList<MemoryHit>>> SearchAsync(MemoryQuery query, CancellationToken cancellationToken);

    /// <summary>
    /// Forgets an end user across every memory of the tenant (L07, section 5.3; C6.4): their messages and items, with their
    /// records, and their messages among the sources of other users' items. The caller is the user themselves, or a tenant
    /// administrator. A second call finds nothing and reports zeros.
    /// </summary>
    /// <param name="subject">The end user's subject.</param>
    /// <param name="cancellationToken">Cancels the forgetting.</param>
    Task<Result<UserForgetReport>> ForgetUserAsync(string subject, CancellationToken cancellationToken) =>
        Task.FromResult<Result<UserForgetReport>>(Error.NotImplemented("memory.forget_unavailable", "This host cannot forget a user."));
}

/// <summary>What forgetting a user removed from one memory (C6.4).</summary>
/// <param name="Id">The memory.</param>
/// <param name="Name">Its name.</param>
/// <param name="Messages">The user's messages removed.</param>
/// <param name="Items">The items removed: the user's, and other users' left with no source in a memory that is not shared.</param>
public sealed record MemoryForgetCount(Guid Id, string Name, int Messages, int Items);

/// <summary>The totals of forgetting a user.</summary>
/// <param name="Messages">The messages removed.</param>
/// <param name="Items">The items removed.</param>
public sealed record MemoryForgetTotal(int Messages, int Items);

/// <summary>What forgetting a user removed (L10, section 5; C6.4): by memory, the memories where nothing was found left out.</summary>
/// <param name="Memories">The memories that held something of the user.</param>
/// <param name="Total">The totals.</param>
public sealed record UserForgetReport(IReadOnlyList<MemoryForgetCount> Memories, MemoryForgetTotal Total);

