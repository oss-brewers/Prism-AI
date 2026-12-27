using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Domain;

/// <summary>
/// A stored file of a workspace, addressed by the SHA-256 of its content (FR-FILE-004): identical uploads share one
/// blob, which counts the documents and files that refer to it and is collected once none does.
/// </summary>
internal sealed class Blob : IWorkspaceOwned
{
    private Blob()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    /// <summary>The SHA-256 of the content, in lower-case hexadecimal.</summary>
    public string Sha256 { get; private set; } = string.Empty;

    public long SizeBytes { get; private set; }

    public string MediaType { get; private set; } = string.Empty;

    /// <summary>The key of the content in the blob store.</summary>
    public string StorageKey { get; private set; } = string.Empty;

    public int RefCount { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    /// <summary>When the last reference went, for the collector's grace period; null while referred to.</summary>
    public DateTimeOffset? UnreferencedSince { get; private set; }

    public static Blob Create(Guid id, WorkspaceId workspace, string sha256, long size, string mediaType, string storageKey, DateTimeOffset now) => new()
    {
        Id = id,
        WorkspaceId = workspace,
        Sha256 = sha256,
        SizeBytes = size,
        MediaType = mediaType,
        StorageKey = storageKey,
        RefCount = 1,
        CreatedAt = Times.Stored(now),
    };

    /// <summary>Another document or file refers to the blob.</summary>
    public void AddReference()
    {
        RefCount++;
        UnreferencedSince = null;
    }

    /// <summary>A reference went; the last one starts the collector's grace period. Releasing more than were added is a defect.</summary>
    public Result Release(DateTimeOffset now)
    {
        if (RefCount == 0)
        {
            return Error.Conflict(DocumentErrorCodes.StateInvalid, $"The blob {Id} has no reference left to release.");
        }

        RefCount--;
        UnreferencedSince = RefCount == 0 ? Times.Stored(now) : null;
        return Result.Success();
    }
}

/// <summary>The states of a document's ingestion (FR-ING-002).</summary>
internal enum DocumentStatus
{
    Pending = 0,
    Queued = 1,
    Running = 2,
    Succeeded = 3,
    Failed = 4,
    Cancelled = 5,
}

/// <summary>The legal changes of a document's state: anything else is impossible (FR-ING-002).</summary>
internal static class DocumentTransitions
{
    private static readonly Dictionary<DocumentStatus, DocumentStatus[]> _legal = new()
    {
        // A new document waits until it is parsed; a finished one may be parsed again or retried.
        [DocumentStatus.Pending] = [DocumentStatus.Queued],
        [DocumentStatus.Queued] = [DocumentStatus.Running, DocumentStatus.Cancelled, DocumentStatus.Failed],
        [DocumentStatus.Running] = [DocumentStatus.Succeeded, DocumentStatus.Failed, DocumentStatus.Cancelled],
        [DocumentStatus.Succeeded] = [DocumentStatus.Queued],
        [DocumentStatus.Failed] = [DocumentStatus.Queued],
        [DocumentStatus.Cancelled] = [DocumentStatus.Queued],
    };

    public static bool IsLegal(DocumentStatus from, DocumentStatus to) => _legal.TryGetValue(from, out var targets) && targets.Contains(to);

    /// <summary>The wire name of a state.</summary>
    public static string Name(DocumentStatus status) => status switch
    {
        DocumentStatus.Pending => "pending",
        DocumentStatus.Queued => "queued",
        DocumentStatus.Running => "running",
        DocumentStatus.Succeeded => "succeeded",
        DocumentStatus.Failed => "failed",
        _ => "cancelled",
    };

    public static bool TryParse(string? text, out DocumentStatus status) => Enum.TryParse(text, ignoreCase: true, out status) && Enum.IsDefined(status);
}

/// <summary>
/// A document of a dataset (design document 02, section 4.3): a stored file with its name and sniffed media type, its
/// ingestion state, whether retrieval uses it, and the generations of its index records.
/// </summary>
internal sealed class Document : AggregateRoot<DocumentId>, IWorkspaceOwned
{
    /// <summary>The longest name.</summary>
    public const int MaximumNameLength = 255;

    private Document(DocumentId id)
        : base(id)
    {
    }

    private Document()
        : base(default)
    {
    }

    public WorkspaceId WorkspaceId { get; private set; }

    public DatasetId DatasetId { get; private set; }

    public Guid BlobId { get; private set; }

    /// <summary>The file of the file manager the document was linked from (FR-FILE-003); none for one uploaded to the dataset.</summary>
    public Guid? FileId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    public string MediaType { get; private set; } = string.Empty;

    public long SizeBytes { get; private set; }

    public DocumentStatus Status { get; private set; }

    /// <summary>Whether retrieval uses the document; a disabled one stays indexed (FR-ING-007).</summary>
    public bool Enabled { get; private set; } = true;

    /// <summary>The generation retrieval reads; 0 before the first ingestion succeeds.</summary>
    public int ActiveGeneration { get; private set; }

    /// <summary>The generation being built, which retrieval does not read yet (design document 02, section 5.3).</summary>
    public int? IndexingGeneration { get; private set; }

    public DocumentStats Stats { get; private set; } = DocumentStats.Empty;

    public UserId UploadedBy { get; private set; }

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    /// <summary>The blob of the document's thumbnail (FR-PARSE-032), once one is made; null before, and for a format without one.</summary>
    public string? ThumbnailBlob { get; private set; }

    /// <summary>The parser settings the document reads with in place of its dataset's, and its page ranges (FR-ING-008); null when it has none.</summary>
    public ParserSettings? Overrides { get; private set; }

    /// <summary>The document's own ingestion template pin (L02, section 3), which takes the place of its dataset's pins.</summary>
    public Guid? TemplateVersionId { get; private set; }

    /// <summary>The document's metadata by field (FR-DS-011), which every record of its active generation carries.</summary>
    public Dictionary<string, System.Text.Json.JsonElement> Metadata { get; private set; } = [];

    /// <summary>Where the document came from, for one a connector brought in (FR-CON-009); its records carry it for citations to link back.</summary>
    public string? SourceUrl { get; private set; }

    /// <summary>The longest source address kept.</summary>
    public const int MaximumSourceUrlLength = 2048;

    /// <summary>
    /// Who may read the document, from its source's permission metadata (FR-CON-011); null when every reader of the dataset
    /// may, as for every document that no source restricted.
    /// </summary>
    public DocumentAcl? Access { get; private set; }

    /// <summary>
    /// The platform principals of <see cref="Access"/> with the restricted marker, as its index records carry them, for the
    /// queries that leave out what the caller may not read; null for an open document.
    /// </summary>
    public string[]? AccessPrincipals { get; private set; }

    /// <summary>
    /// Gives the document the access list of its source, or opens it; true when who may read it changed, so that its index
    /// records are to carry the new principals.
    /// </summary>
    public bool SetAccess(DocumentAcl? access, DateTimeOffset now)
    {
        if (DocumentAcl.SameAccess(Access, access))
        {
            return false;
        }

        var before = AccessPrincipals;
        Access = access;
        AccessPrincipals = access is null ? null : [.. access.IndexField];
        UpdatedAt = Times.Stored(now);
        return before is null ? AccessPrincipals is not null : AccessPrincipals is null || !before.SequenceEqual(AccessPrincipals, StringComparer.Ordinal);
    }

    /// <summary>
    /// Gives the document the content of another blob, as a source item that changed brings it (design document 05,
    /// section 14.1): its name, type and size follow; the caller releases the old blob and refers to the new one.
    /// </summary>
    public Result ReplaceContent(Blob blob, string name, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(blob);
        var checkedName = CheckName(name);
        if (checkedName.IsFailure)
        {
            return checkedName.Error;
        }

        BlobId = blob.Id;
        MediaType = blob.MediaType;
        SizeBytes = blob.SizeBytes;
        Name = checkedName.Value;
        UpdatedAt = Times.Stored(now);
        return Result.Success();
    }

    /// <summary>Records where the document came from; an address too long to keep is left out.</summary>
    public void SetSource(Uri? url, DateTimeOffset now)
    {
        SourceUrl = url?.AbsoluteUri is { Length: <= MaximumSourceUrlLength } address ? address : null;
        UpdatedAt = Times.Stored(now);
    }

    /// <summary>Gives the document its own parser settings; settings with nothing given clear them.</summary>
    public void SetOverrides(ParserSettings overrides, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(overrides);
        Overrides = overrides == new ParserSettings() ? null : overrides;
        UpdatedAt = Times.Stored(now);
    }

    /// <summary>Gives the document's metadata the values given and takes the fields named from it; true when it changed.</summary>
    public bool ChangeMetadata(IReadOnlyDictionary<string, System.Text.Json.JsonElement> set, IEnumerable<string> remove, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(remove);
        var changed = new Dictionary<string, System.Text.Json.JsonElement>(Metadata, StringComparer.Ordinal);
        foreach (var name in remove)
        {
            changed.Remove(name);
        }

        foreach (var (name, value) in set)
        {
            changed[name] = value.Clone();
        }

        if (changed.Count == Metadata.Count && changed.All(entry => Metadata.TryGetValue(entry.Key, out var old) && old.GetRawText() == entry.Value.GetRawText()))
        {
            return false;
        }

        Metadata = changed;
        UpdatedAt = Times.Stored(now);
        return true;
    }

    /// <summary>Records the document's thumbnail.</summary>
    public void SetThumbnail(string blobKey, DateTimeOffset now)
    {
        ThumbnailBlob = blobKey;
        UpdatedAt = Times.Stored(now);
    }

    public static Result<Document> Create(DocumentId id, WorkspaceId workspace, DatasetId dataset, Blob blob, string name, UserId uploadedBy, DateTimeOffset now, Guid? file = null)
    {
        var checkedName = CheckName(name);
        if (checkedName.IsFailure)
        {
            return checkedName.Error;
        }

        var at = Times.Stored(now);
        var document = new Document(id)
        {
            WorkspaceId = workspace,
            DatasetId = dataset,
            BlobId = blob.Id,
            FileId = file,
            Name = checkedName.Value,
            MediaType = blob.MediaType,
            SizeBytes = blob.SizeBytes,
            Status = DocumentStatus.Pending,
            UploadedBy = uploadedBy,
            CreatedAt = at,
            UpdatedAt = at,
        };
        return document;
    }

    /// <summary>Moves to another state, if the change is legal, and records it.</summary>
    public Result MoveTo(DocumentStatus target, DateTimeOffset now)
    {
        if (!DocumentTransitions.IsLegal(Status, target))
        {
            return Error.Conflict(DocumentErrorCodes.StateInvalid, $"A document that is {DocumentTransitions.Name(Status)} cannot become {DocumentTransitions.Name(target)}.");
        }

        var from = Status;
        Status = target;
        UpdatedAt = Times.Stored(now);
        AddDomainEvent(new DocumentStatusChanged(Id, WorkspaceId, DatasetId, from, target, UpdatedAt));
        return Result.Success();
    }

    public Result Rename(string name, DateTimeOffset now)
    {
        var checkedName = CheckName(name);
        if (checkedName.IsFailure)
        {
            return checkedName.Error;
        }

        Name = checkedName.Value;
        UpdatedAt = Times.Stored(now);
        return Result.Success();
    }

    /// <summary>The document's generation being built is now this one; retrieval keeps reading the active one.</summary>
    public void BeginIndexing(int generation, DateTimeOffset now)
    {
        if (IndexingGeneration != generation)
        {
            IndexingGeneration = generation;
            UpdatedAt = Times.Stored(now);
        }
    }

    /// <summary>
    /// The generation built becomes the one retrieval reads, with its counts (design document 02, section 5.3, step 4); the
    /// one it replaces stays named as being indexed, so the document stays in the transition set until the switch completes.
    /// </summary>
    public void Activate(int generation, DocumentStats stats, DateTimeOffset now)
    {
        var replaced = ActiveGeneration;
        ActiveGeneration = generation;
        IndexingGeneration = replaced;
        Stats = stats;
        UpdatedAt = Times.Stored(now);
    }

    /// <summary>The document leaves the transition set: no generation of it is being built or retired any more.</summary>
    public void FinishIndexing(DateTimeOffset now)
    {
        if (IndexingGeneration is not null)
        {
            IndexingGeneration = null;
            UpdatedAt = Times.Stored(now);
        }
    }

    public void SetEnabled(bool enabled, DateTimeOffset now)
    {
        Enabled = enabled;
        UpdatedAt = Times.Stored(now);
    }

    private static Result<string> CheckName(string? name)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        return trimmed.Length is 0 or > MaximumNameLength
            ? new ValidationError([new("name", $"A document's name has 1 to {MaximumNameLength} characters.")], DocumentErrorCodes.Invalid)
            : trimmed;
    }
}

/// <summary>The states of a document's generation: built, then read, then retired and removed (design document 02, section 5.3).</summary>
internal enum GenerationState
{
    Building = 0,
    Active = 1,
    Retiring = 2,
    Removed = 3,
}

/// <summary>One generation of a document's index records, with the hashes of the configuration and content it was made from.</summary>
internal sealed class DocumentGeneration : IWorkspaceOwned
{
    private static readonly Dictionary<GenerationState, GenerationState[]> _legal = new()
    {
        [GenerationState.Building] = [GenerationState.Active, GenerationState.Removed],
        [GenerationState.Active] = [GenerationState.Retiring],
        [GenerationState.Retiring] = [GenerationState.Removed],
        [GenerationState.Removed] = [],
    };

    private DocumentGeneration()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public DocumentId DocumentId { get; private set; }

    public int Generation { get; private set; }

    public GenerationState State { get; private set; }

    public string ConfigHash { get; private set; } = string.Empty;

    public string ContentHash { get; private set; } = string.Empty;

    public int ChunkCount { get; private set; }

    /// <summary>The blob keys of the stage results the generation was made from, which a rebuild reads again (design document 02, section 5.4).</summary>
    public IReadOnlyList<string> StageResults { get; private set; } = [];

    public static DocumentGeneration Begin(Guid id, WorkspaceId workspace, DocumentId document, int generation, string configHash, string contentHash) => new()
    {
        Id = id,
        WorkspaceId = workspace,
        DocumentId = document,
        Generation = generation,
        State = GenerationState.Building,
        ConfigHash = configHash,
        ContentHash = contentHash,
    };

    /// <summary>
    /// A generation that was given up is built again, as a retry of a failed run does with the same number, from the
    /// configuration and content given. Any other is left as it is.
    /// </summary>
    public void Rebuild(string configHash, string contentHash)
    {
        if (State == GenerationState.Removed)
        {
            State = GenerationState.Building;
            ConfigHash = configHash;
            ContentHash = contentHash;
            ChunkCount = 0;
            StageResults = [];
        }
    }

    /// <summary>The generation becomes the one retrieval reads, with its chunk count and stage results.</summary>
    public Result Activate(int chunks, IReadOnlyList<string> stageResults)
    {
        var moved = MoveTo(GenerationState.Active);
        if (moved.IsSuccess)
        {
            ChunkCount = chunks;
            StageResults = [.. stageResults];
        }

        return moved;
    }

    public Result MoveTo(GenerationState target)
    {
        if (!_legal[State].Contains(target))
        {
            return Error.Conflict(DocumentErrorCodes.StateInvalid, $"A generation that is {State} cannot become {target}.");
        }

        State = target;
        return Result.Success();
    }
}

/// <summary>A document's state changed (FR-ING-002: the history shows each change).</summary>
internal sealed record DocumentStatusChanged(DocumentId Document, WorkspaceId Workspace, DatasetId Dataset, DocumentStatus From, DocumentStatus To, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>Times as PostgreSQL keeps them, to the microsecond.</summary>
internal static class Times
{
    public static DateTimeOffset Stored(DateTimeOffset time) => new(time.Ticks - (time.Ticks % 10), time.Offset);
}

/// <summary>
/// A row of a Table-template document in its dataset's relational projection (design document 06, section 15): every
/// column, typed, of one row of one generation. SQL question answering reads the rows of the active generation.
/// </summary>
internal sealed class DatasetRowRecord : IWorkspaceOwned
{
    private DatasetRowRecord()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public DatasetId DatasetId { get; private set; }

    public DocumentId DocumentId { get; private set; }

    public int Generation { get; private set; }

    public int RowIndex { get; private set; }

    public Dictionary<string, System.Text.Json.JsonElement> Fields { get; private set; } = [];

    public static DatasetRowRecord Create(Guid id, WorkspaceId workspace, DatasetId dataset, DocumentId document, int generation, int rowIndex, IReadOnlyDictionary<string, System.Text.Json.JsonElement> fields) => new()
    {
        Id = id,
        WorkspaceId = workspace,
        DatasetId = dataset,
        DocumentId = document,
        Generation = generation,
        RowIndex = rowIndex,
        Fields = new Dictionary<string, System.Text.Json.JsonElement>(fields, StringComparer.Ordinal),
    };
}

/// <summary>
/// A manual change to a chunk of a document (design document 02, section 4.3; FR-CHK-003…006): an edit, an addition, a
/// disabling or a deletion, made to the document's active generation. An index rebuild applies it again; a re-parse drops it.
/// </summary>
internal sealed class ChunkOverride : IWorkspaceOwned
{
    private ChunkOverride()
    {
    }

    public Guid Id { get; private set; }

    public WorkspaceId WorkspaceId { get; private set; }

    public DatasetId DatasetId { get; private set; }

    public DocumentId DocumentId { get; private set; }

    /// <summary>The generation the change was made to, or applied to again.</summary>
    public int Generation { get; private set; }

    /// <summary>The chunk's own id, which the index records of every generation made from the same chunks name.</summary>
    public string ChunkId { get; private set; } = string.Empty;

    /// <summary>One of <see cref="ChunkOverrideKinds"/>.</summary>
    public string Kind { get; private set; } = string.Empty;

    /// <summary>What an edit or an addition gives the chunk.</summary>
    public ChunkPatch Patch { get; private set; } = new();

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public static ChunkOverride Create(Guid id, WorkspaceId workspace, DatasetId dataset, DocumentId document, int generation, string chunkId, string kind, ChunkPatch patch, DateTimeOffset now) => new()
    {
        Id = id,
        WorkspaceId = workspace,
        DatasetId = dataset,
        DocumentId = document,
        Generation = generation,
        ChunkId = chunkId,
        Kind = kind,
        Patch = patch,
        CreatedAt = Times.Stored(now),
        UpdatedAt = Times.Stored(now),
    };

    /// <summary>Takes a further change: the parts the patch gives replace those it had.</summary>
    public void Merge(ChunkPatch patch, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(patch);
        Patch = new ChunkPatch(patch.Text ?? Patch.Text, patch.Keywords ?? Patch.Keywords, patch.Questions ?? Patch.Questions, patch.Tags ?? Patch.Tags, patch.Ordinal ?? Patch.Ordinal);
        UpdatedAt = Times.Stored(now);
    }

    /// <summary>The change now belongs to the generation given, which was rebuilt from the chunks it was made to.</summary>
    public void MoveTo(int generation) => Generation = generation;

    public ChunkOverrideDto ToDto() => new(ChunkId, Kind, Patch);
}

/// <summary>A document's own parser settings over its dataset's (FR-ING-008).</summary>
internal static class DocumentOverrides
{
    /// <summary>The dataset's settings with each one the document gives in its place.</summary>
    public static ParserSettings Merge(ParserSettings dataset, ParserSettings? document)
    {
        ArgumentNullException.ThrowIfNull(dataset);
        return document is null
            ? dataset
            : new ParserSettings(document.PageRanges ?? dataset.PageRanges, document.Ocr ?? dataset.Ocr, document.Vision ?? dataset.Vision, document.SpeechModel ?? dataset.SpeechModel, document.ParserId ?? dataset.ParserId);
    }
}
