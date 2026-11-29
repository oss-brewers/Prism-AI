using PrismRag.Identity.Contracts;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.Models.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Domain;

/// <summary>
/// The built-in templates of FR-CHUNK-010 and the settings each starts with. Only <c>general</c> and <c>one</c> have
/// their pipelines in release R1 (WP-3.11); the others are accepted so that a dataset can be set up ahead of them.
/// </summary>
internal static class ParsingModeDefaults
{
    /// <summary>The template a dataset starts with when none is chosen.</summary>
    public const string DefaultTemplate = "general";

    /// <summary>The template ids, as the API and the pipelines name them.</summary>
    public static IReadOnlyList<string> Templates { get; } =
        ["general", "qa", "manual", "table", "paper", "book", "laws", "presentation", "picture", "one", "audio", "email"];

    /// <summary>The recommended chunk size, and its bounds (FR-CHUNK-001).</summary>
    public const int ChunkSize = 512;

    public const int MinimumChunkSize = 64;

    public const int MaximumChunkSize = 8192;

    /// <summary>The largest overlap, as a share of the chunk size (FR-CHUNK-002).</summary>
    public const int MaximumOverlapPercent = 50;

    /// <summary>The weight of a document's name in its chunks' vectors (design document 05, section 11).</summary>
    public const double FilenameWeight = 0.1;

    /// <summary>The fields that may be embedded (FR-IDX-002).</summary>
    public static IReadOnlyList<string> EmbeddableFields { get; } = ["text", "questions", "summary"];

    /// <summary>A new line, then the sentence ends of Latin and CJK scripts (FR-CHUNK-003).</summary>
    public static IReadOnlyList<string> Delimiters { get; } = ["\n", "。", "！", "？", ".", "!", "?"];

    /// <summary>The settings a template starts with. Every template shares them in this release; later ones add their own.</summary>
    public static ParsingMode For(string template) => new(
        template,
        PipelineVersionId: null,
        new ParserSettings(),
        new ChunkerSettings(ChunkSize, OverlapPercent: 0, Delimiters),
        new IndexerSettings(FilenameWeight, ["text"]));

    public static bool IsTemplate(string template) => Templates.Contains(template, StringComparer.Ordinal);

    /// <summary>
    /// The parsing mode a request asks for: the template's defaults, with the settings the request gives in their
    /// place; or the failures of the fields that are wrong.
    /// </summary>
    public static Result<ParsingMode> Resolve(string? template, ParserSettings? parser, ChunkerSettings? chunker, IndexerSettings? indexer, ParsingMode? current = null)
    {
        var chosen = template ?? current?.Template ?? DefaultTemplate;
        if (!IsTemplate(chosen))
        {
            return Error.Validation(KnowledgeErrors.TemplateUnknown, $"There is no built-in template '{chosen}'. The templates are: {string.Join(", ", Templates)}.");
        }

        // A new template starts from its own defaults; the same template keeps what the dataset had.
        var start = current is not null && current.Template == chosen ? current : For(chosen);
        var mode = start with
        {
            Parser = parser ?? start.Parser,
            Chunker = chunker ?? start.Chunker,
            Indexer = indexer ?? start.Indexer,
        };
        var failures = new List<KeyValuePair<string, string>>();
        if (mode.Chunker.ChunkSize is < MinimumChunkSize or > MaximumChunkSize)
        {
            failures.Add(new("chunker.chunkSize", $"The chunk size is {MinimumChunkSize} to {MaximumChunkSize} tokens."));
        }

        if (mode.Chunker.OverlapPercent is < 0 or > MaximumOverlapPercent)
        {
            failures.Add(new("chunker.overlapPercent", $"The overlap is 0 to {MaximumOverlapPercent} per cent of the chunk size."));
        }

        if (mode.Chunker.Delimiters is not { Count: > 0 } delimiters || delimiters.Any(string.IsNullOrEmpty))
        {
            failures.Add(new("chunker.delimiters", "Give at least one delimiter, none of them empty."));
        }

        if (mode.Indexer.FilenameWeight is < 0 or > 1 || double.IsNaN(mode.Indexer.FilenameWeight))
        {
            failures.Add(new("indexer.filenameWeight", "The filename weight is 0 to 1."));
        }

        if (mode.Indexer.EmbeddedFields is not { Count: > 0 } fields || fields.Any(field => !EmbeddableFields.Contains(field, StringComparer.Ordinal)))
        {
            failures.Add(new("indexer.embeddedFields", $"Embed one or more of: {string.Join(", ", EmbeddableFields)}."));
        }

        if (mode.Parser.PageRanges is { } ranges && !PageRanges.IsValid(ranges))
        {
            failures.Add(new("parser.pageRanges", "Write the pages as ranges such as 1-10,15."));
        }

        if (mode.Parser.Vision?.Model is { } vision && !ModelRef.TryParse(vision, out _))
        {
            failures.Add(new("parser.vision.model", "Name the vision model as model@instance@provider."));
        }

        if (mode.Parser.Vision?.Prompt is { Length: > 4000 })
        {
            failures.Add(new("parser.vision.prompt", "The prompt is at most 4,000 characters."));
        }

        if (mode.Parser.ParserId is { } parserId && !ParserIds.IsValid(parserId))
        {
            failures.Add(new("parser.parserId", "Name the parser by its id in the catalogue, such as vision.pdf."));
        }

        if (mode.Parser.SpeechModel is { } speech && !ModelRef.TryParse(speech, out _))
        {
            failures.Add(new("parser.speechModel", "Name the speech-to-text model as model@instance@provider."));
        }

        return failures.Count > 0 ? new ValidationError(failures, KnowledgeErrors.DatasetInvalid) : mode;
    }
}

/// <summary>The id of a parser, as the catalogue gives it: lower-case words joined by dots or hyphens, such as <c>document-intelligence.layout</c>.</summary>
internal static partial class ParserIds
{
    public static bool IsValid(string text) => text.Length <= 100 && Pattern().IsMatch(text);

    [System.Text.RegularExpressions.GeneratedRegex("^[a-z0-9]+([.-][a-z0-9]+)*$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex Pattern();
}

/// <summary>Page ranges such as <c>1-10,15</c>: positive numbers, each range from a lower to a higher page.</summary>
internal static class PageRanges
{
    public static bool IsValid(string text) =>
        text.Split(',').All(part =>
        {
            var bounds = part.Trim().Split('-');
            return bounds.Length is 1 or 2
                && bounds.All(bound => int.TryParse(bound, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var page) && page > 0)
                && (bounds.Length == 1 || int.Parse(bounds[0], System.Globalization.CultureInfo.InvariantCulture) <= int.Parse(bounds[1], System.Globalization.CultureInfo.InvariantCulture));
        });
}

/// <summary>
/// A dataset (design document 02, section 4.3): a named collection of documents of one workspace, with its owner and
/// sharing scope, its embedding model and the dimensions of its vectors, its retrieval priority, its parsing mode and its
/// counts. A deleted dataset is gone from every query at once and purged in the background (FR-DS-009).
/// </summary>
internal sealed class Dataset : AggregateRoot<DatasetId>, IWorkspaceOwned, IShareable
{
    /// <summary>The longest name (FR-DS-001).</summary>
    public const int MaximumNameLength = 128;

    /// <summary>The longest description.</summary>
    public const int MaximumDescriptionLength = 2000;

    /// <summary>The highest retrieval priority (FR-DS-005).</summary>
    public const int MaximumPriority = 100;

    /// <summary>The language of a dataset that names none.</summary>
    public const string DefaultLanguage = "en";

    private Dataset(DatasetId id)
        : base(id)
    {
    }

    private Dataset()
        : base(default)
    {
    }

    public WorkspaceId WorkspaceId { get; private set; }

    public UserId OwnerUserId { get; private set; }

    public string Name { get; private set; } = string.Empty;

    /// <summary>The name as uniqueness compares it, which a unique index of the owner's live datasets holds.</summary>
    public string NameKey { get; private set; } = string.Empty;

    public string? Description { get; private set; }

    public string Language { get; private set; } = DefaultLanguage;

    public SharingScope SharingScope { get; private set; }

    /// <summary>The embedding model, <c>model@instance@provider</c>.</summary>
    public string EmbeddingModel { get; private set; } = string.Empty;

    public int EmbeddingDimensions { get; private set; }

    public int Priority { get; private set; }

    public ParsingMode ParsingMode { get; private set; } = ParsingModeDefaults.For(ParsingModeDefaults.DefaultTemplate);

    public DatasetStats Stats { get; private set; } = DatasetStats.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>A new, empty dataset; its name, description, language and priority are checked.</summary>
    public static Result<Dataset> Create(
        DatasetId id,
        WorkspaceId workspace,
        UserId owner,
        string name,
        string? description,
        string? language,
        SharingScope scope,
        string embeddingModel,
        int embeddingDimensions,
        int? priority,
        ParsingMode parsingMode,
        DateTimeOffset now)
    {
        var failures = new List<KeyValuePair<string, string>>();
        var checkedName = CheckName(name, failures);
        CheckDescription(description, failures);
        CheckLanguage(language, failures);
        CheckPriority(priority, failures);
        if (embeddingDimensions <= 0)
        {
            failures.Add(new("embeddingModel", "The embedding model does not say the dimensions of its vectors."));
        }

        if (failures.Count > 0)
        {
            return new ValidationError(failures, KnowledgeErrors.DatasetInvalid);
        }

        var at = Stored(now);
        var dataset = new Dataset(id)
        {
            WorkspaceId = workspace,
            OwnerUserId = owner,
            Name = checkedName,
            NameKey = Normalise(checkedName),
            Description = Blank(description),
            Language = language?.Trim() ?? DefaultLanguage,
            SharingScope = scope,
            EmbeddingModel = embeddingModel,
            EmbeddingDimensions = embeddingDimensions,
            Priority = priority ?? 0,
            ParsingMode = parsingMode,
            CreatedAt = at,
            UpdatedAt = at,
        };
        dataset.AddDomainEvent(new DatasetOpened(id, workspace, owner, embeddingModel, embeddingDimensions, at));
        return dataset;
    }

    /// <summary>Changes the settings given; the counts never change here (FR-DS-007).</summary>
    public Result Update(string? name, string? description, string? language, SharingScope? scope, int? priority, ParsingMode? parsingMode, DateTimeOffset now)
    {
        var failures = new List<KeyValuePair<string, string>>();
        var checkedName = name is null ? Name : CheckName(name, failures);
        CheckDescription(description, failures);
        CheckLanguage(language, failures);
        CheckPriority(priority, failures);
        if (failures.Count > 0)
        {
            return new ValidationError(failures, KnowledgeErrors.DatasetInvalid);
        }

        var sharingChanged = scope is { } newScope && newScope != SharingScope;
        var parsingChanged = parsingMode is not null && !Same(parsingMode, ParsingMode);
        Name = checkedName;
        NameKey = Normalise(checkedName);
        Description = description is null ? Description : Blank(description);
        Language = language?.Trim() ?? Language;
        SharingScope = scope ?? SharingScope;
        Priority = priority ?? Priority;
        ParsingMode = parsingMode ?? ParsingMode;
        UpdatedAt = Stored(now);
        AddDomainEvent(new DatasetChanged(Id, WorkspaceId, SharingScope, sharingChanged, parsingChanged, UpdatedAt));
        return Result.Success();
    }

    /// <summary>
    /// Takes another embedding model, which only a dataset without chunks may do (FR-DS-003): the vectors of one model
    /// mean nothing to another. The compatibility check that lets a dataset with chunks change arrives in Phase 5.
    /// </summary>
    public Result ChangeEmbeddingModel(string model, int dimensions, DateTimeOffset now)
    {
        if (model == EmbeddingModel)
        {
            return Result.Success();
        }

        if (Stats.Chunks > 0)
        {
            return Error.Conflict(KnowledgeErrors.EmbeddingModelLocked, $"The dataset has {Stats.Chunks} chunks embedded with {EmbeddingModel}; its embedding model cannot change while it has chunks.");
        }

        if (dimensions <= 0)
        {
            return new ValidationError([new("embeddingModel", "The embedding model does not say the dimensions of its vectors.")], KnowledgeErrors.DatasetInvalid);
        }

        EmbeddingModel = model;
        EmbeddingDimensions = dimensions;
        UpdatedAt = Stored(now);
        return Result.Success();
    }

    /// <summary>Records the counts the ingestion and deletion of documents arrive at.</summary>
    public void RecordStats(DatasetStats stats) => Stats = stats;

    /// <summary>Counts uploaded documents, and records the upload for ingestion to start them when asked (FR-ING-003).</summary>
    public void RecordUpload(IReadOnlyList<DocumentId> documents, long bytes, bool autoParse, DateTimeOffset now)
    {
        Stats = Stats with { Documents = Stats.Documents + documents.Count, Bytes = Stats.Bytes + bytes };
        AddDomainEvent(new DocumentsAdded(Id, WorkspaceId, documents, autoParse, Stored(now)));
    }

    /// <summary>Counts documents removed with their chunks and tokens, and records the removal for ingestion to cancel their runs.</summary>
    public void RecordRemoval(IReadOnlyList<DocumentId> documents, long bytes, long chunks, long tokens, DateTimeOffset now)
    {
        Stats = new DatasetStats(
            Math.Max(0, Stats.Documents - documents.Count),
            Math.Max(0, Stats.Chunks - chunks),
            Math.Max(0, Stats.Tokens - tokens),
            Math.Max(0, Stats.Bytes - bytes));
        AddDomainEvent(new DocumentsRemoved(Id, WorkspaceId, documents, Stored(now)));
    }

    /// <summary>Deletes the dataset: it is gone from every query, and its contents wait for the purge job.</summary>
    public void Delete(DateTimeOffset now)
    {
        if (DeletedAt is not null)
        {
            return;
        }

        DeletedAt = Stored(now);
        AddDomainEvent(new DatasetRemoved(Id, WorkspaceId, DeletedAt.Value));
    }

    /// <summary>The name in the form uniqueness compares: trimmed, and case folded.</summary>
    public static string Normalise(string name) => name.Trim().ToUpperInvariant();

    // PostgreSQL keeps a time to the microsecond, so that what a change answers equals what is read back later.
    private static DateTimeOffset Stored(DateTimeOffset time) => new(time.Ticks - (time.Ticks % 10), time.Offset);

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // Two modes are the same when every setting is, lists included, which the records' own equality does not see into.
    private static bool Same(ParsingMode left, ParsingMode right) =>
        System.Text.Json.JsonSerializer.Serialize(left) == System.Text.Json.JsonSerializer.Serialize(right);

    private static string CheckName(string? name, List<KeyValuePair<string, string>> failures)
    {
        var trimmed = name?.Trim() ?? string.Empty;
        if (trimmed.Length == 0)
        {
            failures.Add(new("name", "Give the dataset a name."));
        }
        else if (trimmed.Length > MaximumNameLength)
        {
            failures.Add(new("name", $"A dataset's name has at most {MaximumNameLength} characters."));
        }

        return trimmed;
    }

    private static void CheckDescription(string? description, List<KeyValuePair<string, string>> failures)
    {
        if (description is { Length: > MaximumDescriptionLength })
        {
            failures.Add(new("description", $"A description has at most {MaximumDescriptionLength} characters."));
        }
    }

    private static void CheckLanguage(string? language, List<KeyValuePair<string, string>> failures)
    {
        if (language is not null && (language.Trim().Length is 0 or > 35 || language.Trim().Any(character => !(char.IsAsciiLetterOrDigit(character) || character == '-'))))
        {
            failures.Add(new("language", "Write the language as a tag such as en or pt-BR."));
        }
    }

    private static void CheckPriority(int? priority, List<KeyValuePair<string, string>> failures)
    {
        if (priority is < 0 or > MaximumPriority)
        {
            failures.Add(new("priority", $"The priority is 0 to {MaximumPriority}."));
        }
    }
}

/// <summary>A dataset was created.</summary>
internal sealed record DatasetOpened(DatasetId Dataset, WorkspaceId Workspace, UserId Owner, string EmbeddingModel, int EmbeddingDimensions, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A dataset's settings changed.</summary>
internal sealed record DatasetChanged(DatasetId Dataset, WorkspaceId Workspace, SharingScope Scope, bool SharingChanged, bool ParsingChanged, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>Documents were added to a dataset.</summary>
internal sealed record DocumentsAdded(DatasetId Dataset, WorkspaceId Workspace, IReadOnlyList<DocumentId> Documents, bool AutoParse, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>Documents were removed from a dataset.</summary>
internal sealed record DocumentsRemoved(DatasetId Dataset, WorkspaceId Workspace, IReadOnlyList<DocumentId> Documents, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A dataset was deleted.</summary>
internal sealed record DatasetRemoved(DatasetId Dataset, WorkspaceId Workspace, DateTimeOffset OccurredAt) : IDomainEvent;
