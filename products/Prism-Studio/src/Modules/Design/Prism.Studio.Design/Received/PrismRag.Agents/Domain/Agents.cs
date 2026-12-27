using PrismRag.Abstractions.Access;
using PrismRag.Agents.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Agents.Domain;

/// <summary>
/// An agent (design document 02, section 4.7; FR-AGT-002…007): a canvas being edited as its draft, and the immutable
/// versions published from it, of which one is the version its runs use. It has an owner and a sharing scope, its kind
/// follows its draft's Begin mode, and a deleted one is gone from every query.
/// </summary>
internal sealed class Agent : AggregateRoot<AgentId>, IWorkspaceOwned, IShareable
{
    public const int MaximumNameLength = 128;

    public const int MaximumDescriptionLength = 2000;

    public const int MaximumTags = 20;

    public const int MaximumTagLength = 50;

    private Agent(AgentId id)
        : base(id)
    {
    }

    private Agent()
        : base(default)
    {
    }

    public WorkspaceId WorkspaceId { get; private set; }

    public UserId OwnerUserId { get; private set; }

    public SharingScope SharingScope { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    /// <summary><c>conversational</c>, <c>task</c> or <c>webhook</c>, from the draft's Begin mode.</summary>
    public string Kind { get; private set; } = AgentKinds.Conversational;

    public List<string> Tags { get; private set; } = [];

    /// <summary>The draft's canvas, in its canonical JSON.</summary>
    public string Draft { get; private set; } = "{}";

    public string DraftHash { get; private set; } = string.Empty;

    /// <summary>The number of the version its runs use, or null before its first publish.</summary>
    public int? PublishedVersion { get; private set; }

    /// <summary>The number the next published version takes.</summary>
    public int NextVersion { get; private set; } = 1;

    /// <summary>Whether its public page, widget and embed tokens are open (FR-AGT-053).</summary>
    public bool IsPublic { get; private set; }

    /// <summary>Whether its public page shows Begin's input form.</summary>
    public bool ExposeInputs { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>A new agent with the draft given; its name, description and tags checked.</summary>
    public static Result<Agent> Create(AgentId id, WorkspaceId workspace, UserId owner, string name, string? description, SharingScope scope, IReadOnlyList<string>? tags, AgentDraft draft, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(draft);
        var agent = new Agent(id) { WorkspaceId = workspace, OwnerUserId = owner, SharingScope = scope, CreatedAt = Stored(now) };
        var failures = new List<KeyValuePair<string, string>>();
        agent.Describe(name, description, failures);
        var cleaned = CleanTags(tags ?? [], failures);
        if (failures.Count > 0)
        {
            return new ValidationError(failures, AgentsErrors.AgentInvalid);
        }

        agent.Tags = cleaned;
        agent.SaveDraft(draft, now);
        return agent;
    }

    /// <summary>Changes the name, the description or the sharing scope; null leaves each as it is, and empty text removes the description.</summary>
    public Result Update(string? name, string? description, SharingScope? scope, DateTimeOffset now)
    {
        var failures = new List<KeyValuePair<string, string>>();
        Describe(name ?? Name, description is null ? Description : description, failures);
        if (failures.Count > 0)
        {
            return new ValidationError(failures, AgentsErrors.AgentInvalid);
        }

        SharingScope = scope ?? SharingScope;
        UpdatedAt = Stored(now);
        return Result.Success();
    }

    /// <summary>Replaces the draft; its kind follows its Begin mode.</summary>
    public void SaveDraft(AgentDraft draft, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(draft);
        Draft = draft.Json;
        DraftHash = draft.Hash;
        Kind = draft.Kind;
        UpdatedAt = Stored(now);
    }

    /// <summary>Replaces the tags.</summary>
    public Result SetTags(IReadOnlyList<string> tags, DateTimeOffset now)
    {
        var failures = new List<KeyValuePair<string, string>>();
        var cleaned = CleanTags(tags ?? [], failures);
        if (failures.Count > 0)
        {
            return new ValidationError(failures, AgentsErrors.AgentInvalid);
        }

        Tags = cleaned;
        UpdatedAt = Stored(now);
        return Result.Success();
    }

    /// <summary>
    /// Publishes the draft as the next version, which the agent's runs use from now on; refused while the draft's
    /// checklist has errors (FR-AGT-004).
    /// </summary>
    public Result<AgentVersion> Publish(Guid versionId, bool checklistHasErrors, string? notes, UserId by, DateTimeOffset now)
    {
        if (checklistHasErrors)
        {
            return Error.Unprocessable(AgentsErrors.ChecklistErrors, "The draft's checklist has errors; fix them before publishing.");
        }

        if (notes is { Length: > AgentVersion.MaximumNotesLength })
        {
            return new ValidationError([new("notes", $"Notes have at most {AgentVersion.MaximumNotesLength} characters.")], AgentsErrors.AgentInvalid);
        }

        var version = new AgentVersion(versionId, WorkspaceId, Id, NextVersion, Blank(notes), Draft, DraftHash, by, Stored(now));
        PublishedVersion = NextVersion;
        NextVersion++;
        UpdatedAt = Stored(now);
        return version;
    }

    /// <summary>Copies a version into the draft (FR-AGT-004).</summary>
    public void Restore(AgentVersion version, AgentDraft draft, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(version);
        if (version.AgentId != Id)
        {
            throw new InvalidOperationException($"The version {version.Number} belongs to another agent.");
        }

        SaveDraft(draft, now);
    }

    /// <summary>Whether a version may be deleted: any but the one the agent publishes.</summary>
    public Result CanDelete(AgentVersion version)
    {
        ArgumentNullException.ThrowIfNull(version);
        return version.Number == PublishedVersion
            ? Error.Conflict(AgentsErrors.VersionPublished, $"Version {version.Number} is the one the agent's runs use; publish another before deleting it.")
            : Result.Success();
    }

    /// <summary>Deletes the agent: it is gone from every query.</summary>
    public void Delete(DateTimeOffset now) => DeletedAt ??= Stored(now);

    /// <summary>Opens or closes it to the public.</summary>
    public void Publishing(bool isPublic, bool exposeInputs, DateTimeOffset now)
    {
        IsPublic = isPublic;
        ExposeInputs = exposeInputs;
        UpdatedAt = Stored(now);
    }

    // PostgreSQL keeps a time to the microsecond, so that what a change answers equals what is read back later.
    internal static DateTimeOffset Stored(DateTimeOffset time) => new(time.Ticks - (time.Ticks % 10), time.Offset);

    internal static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    private static List<string> CleanTags(IReadOnlyList<string> tags, List<KeyValuePair<string, string>> failures)
    {
        var cleaned = tags.Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(tag => tag.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (cleaned.Count > MaximumTags || cleaned.Any(tag => tag.Length > MaximumTagLength))
        {
            failures.Add(new("tags", $"An agent has at most {MaximumTags} tags of at most {MaximumTagLength} characters each."));
        }

        return cleaned;
    }

    private void Describe(string name, string? description, List<KeyValuePair<string, string>> failures)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > MaximumNameLength)
        {
            failures.Add(new("name", $"Give the agent a name of at most {MaximumNameLength} characters."));
        }

        if (description is { Length: > MaximumDescriptionLength })
        {
            failures.Add(new("description", $"A description has at most {MaximumDescriptionLength} characters."));
        }

        if (failures.Count == 0)
        {
            Name = trimmed;
            Description = Blank(description);
        }
    }
}

/// <summary>A canvas ready to be an agent's draft: its canonical JSON, its definition hash and the kind its Begin mode gives.</summary>
/// <param name="Json">The canonical JSON.</param>
/// <param name="Hash">The definition hash.</param>
/// <param name="Kind">The kind.</param>
internal sealed record AgentDraft(string Json, string Hash, string Kind);

/// <summary>A published version of an agent (table <c>agent_versions</c>): immutable, but for the name a person gives it.</summary>
internal sealed class AgentVersion : IWorkspaceOwned
{
    public const int MaximumNotesLength = 4000;

    public const int MaximumNameLength = 128;

    public AgentVersion(Guid id, WorkspaceId workspaceId, AgentId agentId, int number, string? notes, string definition, string definitionHash, UserId publishedBy, DateTimeOffset publishedAt)
    {
        Id = id;
        WorkspaceId = workspaceId;
        AgentId = agentId;
        Number = number;
        Notes = notes;
        Definition = definition;
        DefinitionHash = definitionHash;
        PublishedBy = publishedBy;
        PublishedAt = publishedAt;
    }

    private AgentVersion()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public AgentId AgentId { get; private set; }

    public int Number { get; private set; }

    public string? Name { get; private set; }

    public string? Notes { get; private set; }

    /// <summary>The canvas, in its canonical JSON.</summary>
    public string Definition { get; private set; } = "{}";

    public string DefinitionHash { get; private set; } = string.Empty;

    public UserId PublishedBy { get; private set; }

    public DateTimeOffset PublishedAt { get; private set; }

    /// <summary>Names the version; empty text removes the name.</summary>
    public Result Rename(string? name)
    {
        if (name is { Length: > MaximumNameLength })
        {
            return new ValidationError([new("name", $"A version's name has at most {MaximumNameLength} characters.")], AgentsErrors.AgentInvalid);
        }

        Name = Agent.Blank(name);
        return Result.Success();
    }
}

/// <summary>A template an agent can start from (table <c>agent_templates</c>): seeded, global, one row per slug and locale.</summary>
internal sealed class AgentTemplate
{
    public AgentTemplate(string slug, string locale, string title, string? description, string category, string kind, string definition)
    {
        Slug = slug;
        Locale = locale;
        Title = title;
        Description = description;
        Category = category;
        Kind = kind;
        Definition = definition;
    }

    private AgentTemplate()
    {
    }

    public string Slug { get; private set; } = string.Empty;

    public string Locale { get; private set; } = "en";

    public string Title { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public string Category { get; private set; } = string.Empty;

    public string Kind { get; private set; } = AgentKinds.Conversational;

    /// <summary>The canvas, in its canonical JSON.</summary>
    public string Definition { get; private set; } = "{}";

    /// <summary>Takes the content of a newer seed.</summary>
    public void Refresh(AgentTemplate seed)
    {
        ArgumentNullException.ThrowIfNull(seed);
        Title = seed.Title;
        Description = seed.Description;
        Category = seed.Category;
        Kind = seed.Kind;
        Definition = seed.Definition;
    }
}
