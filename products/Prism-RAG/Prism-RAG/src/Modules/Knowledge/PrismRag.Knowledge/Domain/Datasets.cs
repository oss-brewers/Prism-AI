using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Models;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Knowledge.Contracts;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Knowledge.Domain;

/// <summary>
/// The chunking methods of the built-in ingestion templates (FR-CHUNK-010) and the settings each starts with: what an
/// ingestion template's stages are read against, and what a document ingests with when no template resolves.
/// </summary>
internal static class IngestionDefaults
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
    public static IngestionConfiguration For(string template) => new(
        template,
        new ParserSettings(),
        new ChunkerSettings(ChunkSize, OverlapPercent: 0, Delimiters),
        new IndexerSettings(FilenameWeight, ["text"]));

    public static bool IsTemplate(string template) => Templates.Contains(template, StringComparer.Ordinal);

    /// <summary>The longest child delimiters, in characters.</summary>
    public const int MaximumChildDelimitersLength = 100;

    /// <summary>The most columns the Table template's roles name.</summary>
    public const int MaximumColumnRoles = 500;

    /// <summary>The roles a column may have.</summary>
    public static IReadOnlyList<string> ColumnRoles { get; } = ["auto", "indexing", "metadata", "both"];
}

/// <summary>The checks of parser settings, a document's own (FR-PARSE-013, FR-ING-008).</summary>
internal static class ParserRules
{
    /// <summary>The problems of the settings, each under the prefix given.</summary>
    public static IEnumerable<KeyValuePair<string, string>> Check(ParserSettings parser, string prefix)
    {
        ArgumentNullException.ThrowIfNull(parser);
        if (parser.PageRanges is { } ranges && !PageRanges.IsValid(ranges))
        {
            yield return new($"{prefix}.pageRanges", "Write the pages as ranges such as 1-10,15.");
        }

        if (parser.Vision?.Model is { } vision && !ModelTarget.IsValid(vision))
        {
            yield return new($"{prefix}.vision.model", "Name the vision model as model@instance@provider.");
        }

        if (parser.Vision?.Prompt is { Length: > 4000 })
        {
            yield return new($"{prefix}.vision.prompt", "The prompt is at most 4,000 characters.");
        }

        if (parser.ParserId is { } parserId && !ParserIds.IsValid(parserId))
        {
            yield return new($"{prefix}.parserId", "Name the parser by its id in the catalogue, such as vision.pdf.");
        }

        if (parser.SpeechModel is { } speech && !ModelTarget.IsValid(speech))
        {
            yield return new($"{prefix}.speechModel", "Name the speech-to-text model as model@instance@provider.");
        }
    }
}

/// <summary>The checks of a dataset's enrichment settings (FR-ENR-001, 002, FR-DS-012).</summary>
internal static partial class EnrichmentRules
{
    public const int MaximumKeywords = 30;

    public const int MaximumQuestions = 10;

    public const int MaximumFields = 50;

    public const int MaximumValues = 100;

    public const int MaximumPromptLength = 4000;

    public const int MaximumAutoTags = 10;

    public static IReadOnlyList<string> Types { get; } = ["text", "number", "date", "boolean", "list"];

    public static IReadOnlyList<string> BuiltIn { get; } = ["file_name", "update_time"];

    public static IReadOnlyList<string> Prompts { get; } = ["keywords", "questions", "summary", "documentSummary", "metadata", "tags"];

    public static IEnumerable<KeyValuePair<string, string>> Check(EnrichmentSettings settings)
    {
        if (settings.Keywords is < 0 or > MaximumKeywords)
        {
            yield return new("enrichment.keywords", $"Ask for 0 to {MaximumKeywords} keywords a chunk.");
        }

        if (settings.Questions is < 0 or > MaximumQuestions)
        {
            yield return new("enrichment.questions", $"Ask for 0 to {MaximumQuestions} questions a chunk.");
        }

        if (settings.MetadataFields is { } fields && (fields.Count > MaximumFields
            || fields.Any(field => !FieldName().IsMatch(field.Name ?? string.Empty) || BuiltIn.Contains(field.Name, StringComparer.Ordinal) || !Types.Contains(field.Type, StringComparer.Ordinal)
                || field.Description is { Length: > 500 } || field.Values is { Count: > MaximumValues } || field.Values?.Any(value => string.IsNullOrWhiteSpace(value) || value.Length > 200) == true)
            || fields.Select(field => field.Name).Distinct(StringComparer.Ordinal).Count() != fields.Count))
        {
            yield return new("enrichment.metadataFields", $"Define up to {MaximumFields} fields, each with its own name of letters, digits and underscores (not file_name or update_time), a type ({string.Join(", ", Types)}), and up to {MaximumValues} values.");
        }

        if (settings.BuiltInMetadata is { } builtIn && builtIn.Any(name => !BuiltIn.Contains(name, StringComparer.Ordinal)))
        {
            yield return new("enrichment.builtInMetadata", $"The built-in fields are: {string.Join(", ", BuiltIn)}.");
        }

        if (settings.Prompts is { } prompts && prompts.Any(prompt => !Prompts.Contains(prompt.Key, StringComparer.Ordinal) || string.IsNullOrWhiteSpace(prompt.Value) || prompt.Value.Length > MaximumPromptLength))
        {
            yield return new("enrichment.prompts", $"Give prompts of up to {MaximumPromptLength} characters for: {string.Join(", ", Prompts)}.");
        }

        if (settings.Model is { } model && !ModelTarget.IsValid(model))
        {
            yield return new("enrichment.model", "Name the chat model as model@instance@provider.");
        }

        if (settings.AutoTags is { } tags && (tags.TagSource.IsEmpty || tags.Count is < 1 or > MaximumAutoTags))
        {
            yield return new("enrichment.autoTags", $"Name the tag-source dataset and ask for 1 to {MaximumAutoTags} tags a chunk.");
        }
    }

    [System.Text.RegularExpressions.GeneratedRegex("^[A-Za-z_][A-Za-z0-9_]{0,63}$", System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex FieldName();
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
internal sealed class Dataset : AggregateRoot<DatasetId>, ITenantOwned, IShareable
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

    public TenantId TenantId { get; private set; }

    public string OwnerSubject { get; private set; } = string.Empty;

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

    /// <summary>What it keeps beside its template pins: metadata fields, built-in metadata, tag source (L02, section 3).</summary>
    public DatasetSettings Settings { get; private set; } = DatasetSettings.None;

    public DatasetStats Stats { get; private set; } = DatasetStats.Empty;

    public DateTimeOffset CreatedAt { get; private set; }

    public DateTimeOffset UpdatedAt { get; private set; }

    public DateTimeOffset? DeletedAt { get; private set; }

    /// <summary>Whether its tagged chunks are a tag set that other datasets are tagged from (FR-DS-010).</summary>
    public bool IsTagSource { get; private set; }

    /// <summary>A new, empty dataset; its name, description, language and priority are checked.</summary>
    public static Result<Dataset> Create(
        DatasetId id,
        TenantId workspace,
        string owner,
        string name,
        string? description,
        string? language,
        SharingScope scope,
        string embeddingModel,
        int embeddingDimensions,
        int? priority,
        DatasetSettings? settings,
        DateTimeOffset now)
    {
        var failures = new List<KeyValuePair<string, string>>();
        var checkedName = CheckName(name, failures);
        CheckDescription(description, failures);
        CheckLanguage(language, failures);
        CheckPriority(priority, failures);
        CheckSettings(settings, failures);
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
            TenantId = workspace,
            OwnerSubject = owner,
            Name = checkedName,
            NameKey = Normalise(checkedName),
            Description = Blank(description),
            Language = language?.Trim() ?? DefaultLanguage,
            SharingScope = scope,
            EmbeddingModel = embeddingModel,
            EmbeddingDimensions = embeddingDimensions,
            Priority = priority ?? 0,
            Settings = settings ?? DatasetSettings.None,
            CreatedAt = at,
            UpdatedAt = at,
        };
        dataset.AddDomainEvent(new DatasetOpened(id, workspace, owner, embeddingModel, embeddingDimensions, at));
        return dataset;
    }

    /// <summary>Changes the settings given; the counts never change here (FR-DS-007).</summary>
    public Result Update(string? name, string? description, string? language, SharingScope? scope, int? priority, DatasetSettings? settings, DateTimeOffset now)
    {
        var failures = new List<KeyValuePair<string, string>>();
        var checkedName = name is null ? Name : CheckName(name, failures);
        CheckDescription(description, failures);
        CheckLanguage(language, failures);
        CheckPriority(priority, failures);
        CheckSettings(settings, failures);
        if (failures.Count > 0)
        {
            return new ValidationError(failures, KnowledgeErrors.DatasetInvalid);
        }

        // The profile and the retrieval template are kept unless the update gives them: an update of the metadata fields
        // does not undo a profile applied.
        settings = settings is null ? null : settings with { Profile = settings.Profile ?? Settings.Profile, RetrievalTemplate = settings.RetrievalTemplate ?? Settings.RetrievalTemplate };
        var sharingChanged = scope is { } newScope && newScope != SharingScope;
        var settingsChanged = settings is not null && !Same(settings, Settings);
        Name = checkedName;
        NameKey = Normalise(checkedName);
        Description = description is null ? Description : Blank(description);
        Language = language?.Trim() ?? Language;
        SharingScope = scope ?? SharingScope;
        Priority = priority ?? Priority;
        Settings = settings ?? Settings;
        UpdatedAt = Stored(now);
        AddDomainEvent(new DatasetChanged(Id, TenantId, SharingScope, sharingChanged, settingsChanged, UpdatedAt));
        return Result.Success();
    }

    /// <summary>
    /// Takes another embedding model, which only a dataset without chunks may do (FR-DS-003): the vectors of one model
    /// mean nothing to another. The compatibility check that lets a dataset with chunks change arrives in Phase 5.
    /// </summary>
    /// <summary>
    /// Changes the embedding model (FR-DS-003): freely while the dataset has no chunks; once it has, only to a model of the
    /// same width that passed the compatibility check, and its chunks are not embedded again.
    /// </summary>
    public Result ChangeEmbeddingModel(string model, int dimensions, EmbeddingCompatibility? check, DateTimeOffset now)
    {
        if (model == EmbeddingModel)
        {
            return Result.Success();
        }

        if (Stats.Chunks > 0 && (check is not { Compatible: true } || check.Model != model || dimensions != EmbeddingDimensions))
        {
            return Error.Conflict(KnowledgeErrors.EmbeddingModelLocked, $"The dataset has {Stats.Chunks} chunks embedded with {EmbeddingModel}; {model} {check?.Reason ?? "was not checked against them."}");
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

    /// <summary>
    /// Takes another embedding model once every chunk was embedded again with it (FR-DS-004): the compatibility check of
    /// <see cref="ChangeEmbeddingModel"/> is not needed, as no vector of the old model is searched any more.
    /// </summary>
    public Result Reembed(string model, int dimensions, DateTimeOffset now)
    {
        if (dimensions <= 0)
        {
            return new ValidationError([new("model", "The embedding model does not say the dimensions of its vectors.")], KnowledgeErrors.DatasetInvalid);
        }

        EmbeddingModel = model;
        EmbeddingDimensions = dimensions;
        UpdatedAt = Stored(now);
        return Result.Success();
    }

    /// <summary>Records the counts the ingestion and deletion of documents arrive at.</summary>
    public void RecordStats(DatasetStats stats) => Stats = stats;

    /// <summary>Designates the dataset as a tag source, or no longer.</summary>
    public void DesignateTagSource(bool enabled, DateTimeOffset now)
    {
        IsTagSource = enabled;
        UpdatedAt = now;
    }

    /// <summary>Counts uploaded documents, and records the upload for ingestion to start them when asked (FR-ING-003).</summary>
    public void RecordUpload(IReadOnlyList<DocumentId> documents, long bytes, bool autoParse, DateTimeOffset now)
    {
        Stats = Stats with { Documents = Stats.Documents + documents.Count, Bytes = Stats.Bytes + bytes };
        AddDomainEvent(new DocumentsAdded(Id, TenantId, documents, autoParse, Stored(now)));
    }

    /// <summary>
    /// Counts the content documents were given in place of their own, as a connector's changed items bring it, and
    /// records them as added again, so that ingestion parses them when the dataset parses what is added.
    /// </summary>
    public void RecordContentChange(IReadOnlyList<DocumentId> documents, long bytesDelta, bool autoParse, DateTimeOffset now)
    {
        Stats = Stats with { Bytes = Math.Max(0, Stats.Bytes + bytesDelta) };
        AddDomainEvent(new DocumentsAdded(Id, TenantId, documents, autoParse, Stored(now)));
    }

    /// <summary>Counts documents removed with their chunks and tokens, and records the removal for ingestion to cancel their runs.</summary>
    public void RecordRemoval(IReadOnlyList<DocumentId> documents, long bytes, long chunks, long tokens, DateTimeOffset now)
    {
        Stats = new DatasetStats(
            Math.Max(0, Stats.Documents - documents.Count),
            Math.Max(0, Stats.Chunks - chunks),
            Math.Max(0, Stats.Tokens - tokens),
            Math.Max(0, Stats.Bytes - bytes));
        AddDomainEvent(new DocumentsRemoved(Id, TenantId, documents, Stored(now)));
    }

    /// <summary>Deletes the dataset: it is gone from every query, and its contents wait for the purge job.</summary>
    public void Delete(DateTimeOffset now)
    {
        if (DeletedAt is not null)
        {
            return;
        }

        DeletedAt = Stored(now);
        AddDomainEvent(new DatasetRemoved(Id, TenantId, DeletedAt.Value));
    }

    /// <summary>The name in the form uniqueness compares: trimmed, and case folded.</summary>
    public static string Normalise(string name) => name.Trim().ToUpperInvariant();

    // PostgreSQL keeps a time to the microsecond, so that what a change answers equals what is read back later.
    private static DateTimeOffset Stored(DateTimeOffset time) => new(time.Ticks - (time.Ticks % 10), time.Offset);

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    // Two modes are the same when every setting is, lists included, which the records' own equality does not see into.
    /// <summary>Asks ingestion to ingest again the documents whose configuration changed (an ontology's roll-out).</summary>
    public void AskReapply(DateTimeOffset now) => AddDomainEvent(new DatasetReapplyAsked(Id, TenantId, Stored(now)));

    // What changes the documents' configuration: the profile and the retrieval template do not.
    private static bool Same(DatasetSettings left, DatasetSettings right) =>
        System.Text.Json.JsonSerializer.Serialize(left with { Profile = null, RetrievalTemplate = null }) == System.Text.Json.JsonSerializer.Serialize(right with { Profile = null, RetrievalTemplate = null });

    /// <summary>
    /// Records the RAG profile applied and the retrieval template it names (design 04, section 12): the template is the one
    /// a retrieval or an answer over the dataset takes when the request names neither a template nor a strategy.
    /// </summary>
    public Result RecordProfile(string profile, string? retrievalTemplate, DateTimeOffset now)
    {
        var failures = new List<KeyValuePair<string, string>>();
        var recorded = Settings with { Profile = profile, RetrievalTemplate = retrievalTemplate ?? Settings.RetrievalTemplate };
        CheckSettings(recorded, failures);
        if (failures.Count > 0)
        {
            return new ValidationError(failures, KnowledgeErrors.DatasetInvalid);
        }

        Settings = recorded;
        UpdatedAt = Stored(now);
        AddDomainEvent(new DatasetChanged(Id, TenantId, SharingScope, false, false, UpdatedAt));
        return Result.Success();
    }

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

    private static void CheckSettings(DatasetSettings? settings, List<KeyValuePair<string, string>> failures)
    {
        if (settings is not null)
        {
            failures.AddRange(EnrichmentRules.Check(new EnrichmentSettings(MetadataFields: settings.MetadataFields, BuiltInMetadata: settings.BuiltInMetadata, AutoTags: settings.AutoTags))
                .Select(failure => new KeyValuePair<string, string>(failure.Key.Replace("enrichment.", "settings.", StringComparison.Ordinal), failure.Value)));
            if (settings.Profile is { } profile && (profile.Trim().Length == 0 || profile.Length > MaximumReferenceLength))
            {
                failures.Add(new("settings.profile", $"A profile is named in 1 to {MaximumReferenceLength} characters."));
            }

            if (settings.RetrievalTemplate is { } retrieval && !PrismRag.Templates.Contracts.TemplateReference.TryParse(retrieval, out _))
            {
                failures.Add(new("settings.retrievalTemplate", "Name a retrieval template as name@version, name@sha256:… or builtin/name@version."));
            }
        }
    }

    // The longest template or profile reference a dataset keeps.
    private const int MaximumReferenceLength = 300;

    private static void CheckPriority(int? priority, List<KeyValuePair<string, string>> failures)
    {
        if (priority is < 0 or > MaximumPriority)
        {
            failures.Add(new("priority", $"The priority is 0 to {MaximumPriority}."));
        }
    }
}

/// <summary>A dataset was created.</summary>
internal sealed record DatasetOpened(DatasetId Dataset, TenantId Workspace, string Owner, string EmbeddingModel, int EmbeddingDimensions, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A dataset is to ingest again the documents whose configuration changed.</summary>
internal sealed record DatasetReapplyAsked(DatasetId Dataset, TenantId Workspace, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A dataset's settings changed.</summary>
internal sealed record DatasetChanged(DatasetId Dataset, TenantId Workspace, SharingScope Scope, bool SharingChanged, bool SettingsChanged, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>Documents were added to a dataset.</summary>
internal sealed record DocumentsAdded(DatasetId Dataset, TenantId Workspace, IReadOnlyList<DocumentId> Documents, bool AutoParse, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>Documents were removed from a dataset.</summary>
internal sealed record DocumentsRemoved(DatasetId Dataset, TenantId Workspace, IReadOnlyList<DocumentId> Documents, DateTimeOffset OccurredAt) : IDomainEvent;

/// <summary>A dataset was deleted.</summary>
internal sealed record DatasetRemoved(DatasetId Dataset, TenantId Workspace, DateTimeOffset OccurredAt) : IDomainEvent;
