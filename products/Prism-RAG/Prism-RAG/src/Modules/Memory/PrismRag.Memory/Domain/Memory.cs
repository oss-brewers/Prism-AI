using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Models;
using System.Text;
using System.Text.Json;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Memory.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Memory.Domain;

/// <summary>The extraction settings of a memory as its <c>extraction</c> column keeps them.</summary>
internal sealed record ExtractionSettings
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    /// <summary>The sampling temperature, from 0 to 1.</summary>
    public double Temperature { get; init; }

    /// <summary>The prompts of each extracted type that differ from its defaults.</summary>
    public Dictionary<string, MemoryPromptRequest> Prompts { get; init; } = new(StringComparer.Ordinal);

    public static ExtractionSettings Parse(string? json) =>
        string.IsNullOrWhiteSpace(json) ? new ExtractionSettings() : JsonSerializer.Deserialize<ExtractionSettings>(json, _json) ?? new ExtractionSettings();

    public string ToJson() => JsonSerializer.Serialize(this, _json);
}

/// <summary>
/// A memory (FR-MEM-001…005, FR-MEM-009; table <c>memories</c>): the types it keeps, raw always among them; the embedding
/// model its records are indexed with; the chat model of the extraction; a size limit that the oldest messages and items
/// are forgotten to keep within; the extraction's temperature and prompts; and whether end users' items are kept apart.
/// The embedding model and the types are fixed once it holds messages; the chat model can change at any time.
/// </summary>
internal sealed class Memory : AggregateRoot<Guid>, IWorkspaceOwned, IShareable
{
    public const int MaximumNameLength = 128;

    public const int MaximumDescriptionLength = 2000;

    public const int MaximumPromptLength = 8000;

    /// <summary>The default size limit and, unless the operator raises it, the largest: 5 MiB (FR-MEM-004).</summary>
    public const long DefaultSizeLimitBytes = 5L * 1024 * 1024;

    /// <summary>The smallest size limit, 64 KiB.</summary>
    public const long MinimumSizeLimitBytes = 64L * 1024;

    /// <summary>The forgetting policy: the oldest first.</summary>
    public const string Fifo = "fifo";

    private Memory(Guid id)
        : base(id)
    {
    }

    public WorkspaceId WorkspaceId { get; private set; }

    public UserId OwnerUserId { get; private set; }

    public SharingScope SharingScope { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public string EmbeddingModel { get; private set; } = string.Empty;

    public int EmbeddingDimensions { get; private set; }

    public string? ChatModel { get; private set; }

    public string[] Types { get; private set; } = [MemoryTypes.Raw];

    public long SizeLimitBytes { get; private set; }

    public long SizeBytes { get; private set; }

    public string ForgettingPolicy { get; private set; } = Fifo;

    /// <summary>The extraction settings as JSON.</summary>
    public string Extraction { get; private set; } = "{}";

    public string Isolation { get; private set; } = MemoryIsolations.Shared;

    /// <summary>The place of the last message written, which the next one follows.</summary>
    public long LastSeq { get; private set; }

    /// <summary>Whether it ever held messages, which fixes its embedding model and types (FR-MEM-003).</summary>
    public bool Locked { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>Whether it keeps a type.</summary>
    public bool Keeps(string type) => Types.Contains(type, StringComparer.Ordinal);

    /// <summary>The extracted types it keeps, in their order.</summary>
    public IReadOnlyList<string> ExtractedTypes => [.. MemoryTypes.Extracted.Where(Keeps)];

    /// <summary>
    /// A new memory, or the problems of its request. The embedding model is the one resolved for it, with the dimensions
    /// of its vectors; the largest size limit is the operator's.
    /// </summary>
    public static Result<Memory> Create(Guid id, WorkspaceId workspace, UserId owner, MemoryRequest request, (string Model, int Dimensions) embedding, long largestSizeLimit, DateTimeOffset now)
    {
        var memory = new Memory(id) { WorkspaceId = workspace, OwnerUserId = owner, CreatedAt = now, EmbeddingModel = embedding.Model, EmbeddingDimensions = embedding.Dimensions };
        var applied = memory.Apply(request, embedding, largestSizeLimit, now);
        return applied.IsFailure ? applied.Error : memory;
    }

    /// <summary>
    /// Replaces its settings with the request's. A memory that held messages keeps its embedding model and its types: a
    /// request that changes either is refused with <see cref="MemoryErrors.ConfigLocked"/>.
    /// </summary>
    public Result Replace(MemoryRequest request, (string Model, int Dimensions) embedding, long largestSizeLimit, DateTimeOffset now) => Apply(request, embedding, largestSizeLimit, now);

    /// <summary>Takes places for messages written now, and answers the first; the memory is fixed from now on.</summary>
    public long Append(int count, DateTimeOffset now)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        var first = LastSeq + 1;
        LastSeq += count;
        Locked = true;
        UpdatedAt = now > UpdatedAt ? now : UpdatedAt;
        return first;
    }

    /// <summary>Counts bytes kept, or with a negative number bytes forgotten.</summary>
    public void Grow(long bytes) => SizeBytes = Math.Max(0, SizeBytes + bytes);

    /// <summary>How many bytes are over its limit; none when it is within it.</summary>
    public long Excess => Math.Max(0, SizeBytes - SizeLimitBytes);

    public MemoryDto ToDto(long messages, long items, Func<string, (string System, string User)> defaults)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        var settings = ExtractionSettings.Parse(Extraction);
        var prompts = ExtractedTypes.ToDictionary(type => type, type =>
        {
            var (system, user) = defaults(type);
            var custom = settings.Prompts.GetValueOrDefault(type);
            return new MemoryPromptDto(custom?.SystemPrompt ?? system, custom?.UserPrompt ?? user, custom?.SystemPrompt is not null || custom?.UserPrompt is not null);
        }, StringComparer.Ordinal);
        return new MemoryDto(Id, Name, Description, EmbeddingModel, ChatModel, [.. Types], SizeLimitBytes, SizeBytes, ForgettingPolicy, Isolation,
            new MemoryExtractionDto(settings.Temperature, prompts), SharingScope.ToWireName(), OwnerUserId, Locked, messages, items, CreatedAt, UpdatedAt);
    }

    private Result Apply(MemoryRequest request, (string Model, int Dimensions) embedding, long largestSizeLimit, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        var failures = new List<KeyValuePair<string, string>>();
        var name = request.Name?.Trim() ?? string.Empty;
        if (name.Length is 0 or > MaximumNameLength)
        {
            failures.Add(new("name", $"Give the memory a name of at most {MaximumNameLength} characters."));
        }

        if (request.Description is { Length: > MaximumDescriptionLength })
        {
            failures.Add(new("description", $"A description has at most {MaximumDescriptionLength} characters."));
        }

        var types = Normalise(request.Types, failures);
        var limit = request.SizeLimitBytes ?? Math.Min(DefaultSizeLimitBytes, largestSizeLimit);
        if (limit < MinimumSizeLimitBytes || limit > largestSizeLimit)
        {
            failures.Add(new("sizeLimitBytes", $"The size limit is from {MinimumSizeLimitBytes} to {largestSizeLimit} bytes."));
        }

        var isolation = request.Isolation ?? MemoryIsolations.Shared;
        if (isolation is not (MemoryIsolations.Shared or MemoryIsolations.PerUser))
        {
            failures.Add(new("isolation", "The isolation is shared or per_user."));
        }

        // A scope left out keeps the memory's own: private for a new one.
        var scope = SharingScope;
        if (request.SharingScope is { } named && !SharingScopes.TryParse(named, out scope))
        {
            failures.Add(new("sharingScope", "The sharing scope is private or workspace."));
        }

        var extraction = Settings(request.Extraction, types, failures);
        if (request.ChatModel is { Length: > 500 } || request.ChatModel is { } chat && !ModelTarget.IsValid(chat))
        {
            failures.Add(new("chatModel", "Write the model as model@instance@provider, such as gpt-4o-mini@main@openai."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, MemoryErrors.Invalid);
        }

        // What its records are indexed with, and which types they are, cannot change once it holds messages.
        if (Locked && (!string.Equals(embedding.Model, EmbeddingModel, StringComparison.Ordinal) || !types.SequenceEqual(Types, StringComparer.Ordinal)))
        {
            return Error.Conflict(MemoryErrors.ConfigLocked, "The memory holds messages, so its embedding model and its types are fixed: its records were indexed with the one and sorted into the others. Create another memory to use different ones; the chat model can change at any time.");
        }

        Name = name;
        Description = string.IsNullOrWhiteSpace(request.Description) ? null : request.Description.Trim();
        EmbeddingModel = embedding.Model;
        EmbeddingDimensions = embedding.Dimensions;
        ChatModel = string.IsNullOrWhiteSpace(request.ChatModel) ? null : request.ChatModel.Trim();
        Types = types;
        SizeLimitBytes = limit;
        Isolation = isolation;
        SharingScope = scope;
        Extraction = extraction.ToJson();
        UpdatedAt = now;
        return Result.Success();
    }

    // Raw first and the others in their order, each once; raw cannot be left out.
    private static string[] Normalise(IReadOnlyList<string>? requested, List<KeyValuePair<string, string>> failures)
    {
        if (requested is null)
        {
            return [MemoryTypes.Raw, MemoryTypes.Semantic];
        }

        var unknown = requested.Where(type => !MemoryTypes.All.Contains(type, StringComparer.Ordinal)).ToList();
        if (unknown.Count > 0)
        {
            failures.Add(new("types", $"The types are {string.Join(", ", MemoryTypes.All)}; {string.Join(", ", unknown)} is not one."));
        }

        if (!requested.Contains(MemoryTypes.Raw, StringComparer.Ordinal))
        {
            failures.Add(new("types", "The raw type is always kept: the messages are what the other types are extracted from."));
        }

        return [.. MemoryTypes.All.Where(type => requested.Contains(type, StringComparer.Ordinal))];
    }

    private static ExtractionSettings Settings(MemoryExtractionRequest? request, string[] types, List<KeyValuePair<string, string>> failures)
    {
        if (request is null)
        {
            return new ExtractionSettings();
        }

        var temperature = request.Temperature ?? 0;
        if (!double.IsFinite(temperature) || temperature is < 0 or > 1)
        {
            failures.Add(new("extraction.temperature", "The temperature is from 0 to 1."));
        }

        var prompts = new Dictionary<string, MemoryPromptRequest>(StringComparer.Ordinal);
        foreach (var (type, prompt) in request.Prompts ?? new Dictionary<string, MemoryPromptRequest>())
        {
            if (!MemoryTypes.Extracted.Contains(type, StringComparer.Ordinal))
            {
                failures.Add(new($"extraction.prompts.{type}", $"Prompts are given for the extracted types: {string.Join(", ", MemoryTypes.Extracted)}."));
                continue;
            }

            if (prompt is null || !types.Contains(type, StringComparer.Ordinal))
            {
                continue;
            }

            if (prompt.SystemPrompt is { Length: > MaximumPromptLength } || prompt.UserPrompt is { Length: > MaximumPromptLength })
            {
                failures.Add(new($"extraction.prompts.{type}", $"A prompt has at most {MaximumPromptLength} characters."));
            }

            var system = string.IsNullOrWhiteSpace(prompt.SystemPrompt) ? null : prompt.SystemPrompt;
            var user = string.IsNullOrWhiteSpace(prompt.UserPrompt) ? null : prompt.UserPrompt;
            if (system is not null || user is not null)
            {
                prompts[type] = new MemoryPromptRequest(system, user);
            }
        }

        return new ExtractionSettings { Temperature = double.IsFinite(temperature) ? Math.Clamp(temperature, 0, 1) : 0, Prompts = prompts };
    }
}

/// <summary>A message written to a memory (table <c>memory_messages</c>): kept word for word, the raw type.</summary>
internal sealed class MemoryMessage : IWorkspaceOwned
{
    public const int MaximumContentLength = 64 * 1024;

    public const int MaximumTagLength = 256;

    public Guid Id { get; set; }

    public WorkspaceId WorkspaceId { get; set; }

    public Guid MemoryId { get; set; }

    public long Seq { get; set; }

    public string? AgentId { get; set; }

    public string? SessionId { get; set; }

    public string? EndUser { get; set; }

    public string Role { get; set; } = MemoryRoles.User;

    public string Content { get; set; } = string.Empty;

    public DateTimeOffset At { get; set; }

    /// <summary>When its items were extracted; null while they wait.</summary>
    public DateTimeOffset? ExtractedAt { get; set; }

    /// <summary>When its record was written to the index; null while it waits.</summary>
    public DateTimeOffset? IndexedAt { get; set; }

    public int SizeBytes { get; set; }

    public MemoryMessageDto ToDto() => new(Id, Seq, Role, Content, AgentId, SessionId, EndUser, At, ExtractedAt, SizeBytes);
}

/// <summary>An item extracted from a memory's messages (table <c>memory_items</c>).</summary>
internal sealed class MemoryItem : IWorkspaceOwned
{
    public const int MaximumContentLength = 4000;

    public Guid Id { get; set; }

    public WorkspaceId WorkspaceId { get; set; }

    public Guid MemoryId { get; set; }

    public string Type { get; set; } = MemoryTypes.Semantic;

    public string Content { get; set; } = string.Empty;

    public Guid[] SourceMessageIds { get; set; } = [];

    public string? EndUser { get; set; }

    public string? AgentId { get; set; }

    public string? SessionId { get; set; }

    public DateTimeOffset At { get; set; }

    public DateTimeOffset? ValidFrom { get; set; }

    public DateTimeOffset? ValidTo { get; set; }

    public DateTimeOffset? ForgottenAt { get; set; }

    /// <summary>When its record was last written to the index; null while a change waits for it.</summary>
    public DateTimeOffset? IndexedAt { get; set; }

    public int SizeBytes { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public MemoryItemDto ToDto() =>
        new(Id, Type, Content, [.. SourceMessageIds], EndUser, AgentId, SessionId, At, ValidFrom, ValidTo, ForgottenAt is not null, SizeBytes, CreatedAt, UpdatedAt);
}

/// <summary>How many bytes a text counts for in a memory: its length in UTF-8.</summary>
internal static class MemorySizes
{
    public static int Of(string text) => Encoding.UTF8.GetByteCount(text ?? string.Empty);
}
