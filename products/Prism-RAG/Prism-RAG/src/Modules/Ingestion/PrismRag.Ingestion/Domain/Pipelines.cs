using PrismRag.Abstractions.Access;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Ingestion.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Ingestion.Domain;

/// <summary>
/// A custom ingestion pipeline (design document 02, section 4.4; FR-ING-030, 033): a canvas being edited as its draft, and
/// the immutable numbered versions published from it, which datasets pin. It has an owner and a sharing scope, and a
/// deleted one is gone from every list; its versions stay, so that a dataset pinned to one keeps working.
/// </summary>
internal sealed class IngestionPipeline : AggregateRoot<Guid>, IWorkspaceOwned, IShareable
{
    public const int MaximumNameLength = 128;

    public const int MaximumDescriptionLength = 2000;

    private IngestionPipeline(Guid id)
        : base(id)
    {
    }

    private IngestionPipeline()
        : base(Guid.Empty)
    {
    }

    public WorkspaceId WorkspaceId { get; private set; }

    public UserId OwnerUserId { get; private set; }

    public SharingScope SharingScope { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    /// <summary>The draft's canvas, in its canonical JSON.</summary>
    public string Draft { get; private set; } = "{}";

    public string DraftHash { get; private set; } = string.Empty;

    /// <summary>The number of the latest published version, or null before the first publish.</summary>
    public int? LatestVersion { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>A new pipeline with the draft given; its name and description checked.</summary>
    public static Result<IngestionPipeline> Create(Guid id, WorkspaceId workspace, UserId owner, string name, string? description, SharingScope scope, string draft, string draftHash, DateTimeOffset now)
    {
        var pipeline = new IngestionPipeline(id) { WorkspaceId = workspace, OwnerUserId = owner, SharingScope = scope, CreatedAt = Stored(now) };
        var failures = pipeline.Describe(name, description);
        if (failures.Count > 0)
        {
            return new ValidationError(failures, PipelineErrors.Invalid);
        }

        pipeline.SaveDraft(draft, draftHash, now);
        return pipeline;
    }

    /// <summary>Changes the name, the description or the sharing scope; null leaves each as it is, and empty text removes the description.</summary>
    public Result Update(string? name, string? description, SharingScope? scope, DateTimeOffset now)
    {
        var failures = Describe(name ?? Name, description is null ? Description : description);
        if (failures.Count > 0)
        {
            return new ValidationError(failures, PipelineErrors.Invalid);
        }

        SharingScope = scope ?? SharingScope;
        UpdatedAt = Stored(now);
        return Result.Success();
    }

    /// <summary>Replaces the draft.</summary>
    public void SaveDraft(string draft, string hash, DateTimeOffset now)
    {
        ArgumentException.ThrowIfNullOrEmpty(draft);
        Draft = draft;
        DraftHash = hash;
        UpdatedAt = Stored(now);
    }

    /// <summary>Publishes the draft as the next version; refused while the draft's checklist has errors (FR-ING-030).</summary>
    public Result<IngestionPipelineVersion> Publish(Guid versionId, bool checklistHasErrors, string? notes, UserId by, DateTimeOffset now)
    {
        if (checklistHasErrors)
        {
            return Error.Unprocessable(PipelineErrors.ChecklistErrors, "The draft's checklist has errors; fix them before publishing.");
        }

        if (notes is { Length: > IngestionPipelineVersion.MaximumNotesLength })
        {
            return new ValidationError([new("notes", $"Notes have at most {IngestionPipelineVersion.MaximumNotesLength} characters.")], PipelineErrors.Invalid);
        }

        var number = (LatestVersion ?? 0) + 1;
        var version = new IngestionPipelineVersion(versionId, WorkspaceId, Id, number, string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(), Draft, DraftHash, by, Stored(now));
        LatestVersion = number;
        UpdatedAt = Stored(now);
        return version;
    }

    /// <summary>Deletes the pipeline: it is gone from every list, and its versions stay for the datasets that pin them.</summary>
    public void Delete(DateTimeOffset now) => DeletedAt ??= Stored(now);

    // PostgreSQL keeps a time to the microsecond, so that what a change answers equals what is read back later.
    internal static DateTimeOffset Stored(DateTimeOffset time) => new(time.Ticks - (time.Ticks % 10), time.Offset);

    private List<KeyValuePair<string, string>> Describe(string name, string? description)
    {
        var failures = new List<KeyValuePair<string, string>>();
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length is 0 or > MaximumNameLength)
        {
            failures.Add(new("name", $"A pipeline's name has 1 to {MaximumNameLength} characters."));
        }

        if (description is { Length: > MaximumDescriptionLength })
        {
            failures.Add(new("description", $"A description has at most {MaximumDescriptionLength} characters."));
        }

        if (failures.Count == 0)
        {
            Name = trimmed;
            Description = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        }

        return failures;
    }
}

/// <summary>A published version of a pipeline: its canvas as it was published, never changed (FR-ING-030).</summary>
internal sealed class IngestionPipelineVersion : IWorkspaceOwned
{
    public const int MaximumNotesLength = 4000;

    public IngestionPipelineVersion(Guid id, WorkspaceId workspaceId, Guid pipelineId, int number, string? notes, string definition, string definitionHash, UserId publishedBy, DateTimeOffset publishedAt)
    {
        Id = id;
        WorkspaceId = workspaceId;
        PipelineId = pipelineId;
        Number = number;
        Notes = notes;
        Definition = definition;
        DefinitionHash = definitionHash;
        PublishedBy = publishedBy;
        PublishedAt = publishedAt;
    }

    private IngestionPipelineVersion()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public Guid PipelineId { get; private set; }

    public int Number { get; private set; }

    public string? Notes { get; private set; }

    /// <summary>The canvas, in its canonical JSON.</summary>
    public string Definition { get; private set; } = "{}";

    public string DefinitionHash { get; private set; } = string.Empty;

    public UserId PublishedBy { get; private set; }

    public DateTimeOffset PublishedAt { get; private set; }
}
