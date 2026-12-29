using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Retrieval;

/// <summary>
/// The settings of one retrieval (design document 06, section 1.1), each with the default the design gives. The steps
/// that call a chat model (the multi-turn rewrite, keyword analysis, cross-language expansion, an automatic metadata
/// filter) use <see cref="QueryModel"/>, or the workspace's default chat model.
/// </summary>
public sealed record RetrievalSettings
{
    /// <summary>The settings that leave every default.</summary>
    public static RetrievalSettings Default { get; } = new();

    /// <summary>The relevance below which a result is dropped, from 0 to 1 (FR-RET-003).</summary>
    public double SimilarityThreshold { get; init; } = 0.2;

    /// <summary>The weight of keyword similarity in the relevance, from 0 to 1; the vector weight is the rest (FR-RET-002).</summary>
    public double KeywordWeight { get; init; } = 0.7;

    /// <summary>How many candidates the ranking step scores, from 1 to 1,024 (FR-RET-004).</summary>
    public int RerankCandidates { get; init; } = 64;

    /// <summary>How many results are returned, from 1 to <see cref="RerankCandidates"/> (FR-RET-004).</summary>
    public int TopN { get; init; } = 8;

    /// <summary>The fusion strategy of a store that does not fuse: <c>weighted-sum</c>, <c>rrf</c> or a plugin's id (FR-RET-009).</summary>
    public string Fusion { get; init; } = "weighted-sum";

    /// <summary>The kinds of chunk to search, as the index names them; null for every kind.</summary>
    public IReadOnlyList<string>? Kinds { get; init; }

    /// <summary>Whether results carry their text with the matched terms marked.</summary>
    public bool Highlight { get; init; } = true;

    /// <summary>The rerank model (<c>model@instance@provider</c>) whose scores replace the vector similarity; none by default (FR-RET-005, FR-MOD-017).</summary>
    public string? RerankModel { get; init; }

    /// <summary>Whether a follow-up question is rewritten, with the conversation's last turns, into one that stands alone (FR-RET-010).</summary>
    public bool MultiTurn { get; init; }

    /// <summary>Whether a model picks up to eight key terms of the question, which the keyword search adds (FR-RET-012).</summary>
    public bool KeywordAnalysis { get; init; }

    /// <summary>The languages the question is also translated into and searched in, as language tags (FR-RET-012); none by default.</summary>
    public IReadOnlyList<string>? CrossLanguages { get; init; }

    /// <summary>The metadata filter (FR-RET-013); none by default.</summary>
    public MetadataFilterSettings? MetadataFilter { get; init; }

    /// <summary>Whether a child chunk found is replaced by its parent, once however many of its children were (FR-RET-014).</summary>
    public bool ExpandParents { get; init; } = true;

    /// <summary>The chat model of the steps that call one (<c>model@instance@provider</c>); the workspace's default when not set.</summary>
    public string? QueryModel { get; init; }

    /// <summary>Whether a result of a document with a compiled outline is widened to its enclosing section, within <see cref="StructureBudget"/> (FR-RET-015).</summary>
    public bool ExpandStructure { get; init; }

    /// <summary>The most tokens a result widened to its section holds, from 64 to 8,192.</summary>
    public int StructureBudget { get; init; } = 1024;

    /// <summary>Whether the chunks of the graph's neighbours of what the question names are added, at most a quarter of <see cref="TopN"/> (design document 05, section 13.3).</summary>
    public bool ExpandGraph { get; init; }

    /// <summary>The first setting out of its range, as <c>field: what is wrong</c>, or null; the fusion is checked by the service, which knows the strategies.</summary>
    public string? Problem() =>
        SimilarityThreshold is < 0 or > 1 || double.IsNaN(SimilarityThreshold) ? "similarityThreshold: from 0 to 1."
        : KeywordWeight is < 0 or > 1 || double.IsNaN(KeywordWeight) ? "keywordWeight: from 0 to 1."
        : RerankCandidates is < 1 or > MaximumCandidates ? $"rerankCandidates: from 1 to {MaximumCandidates}."
        : TopN < 1 || TopN > RerankCandidates ? "topN: from 1 to rerankCandidates."
        : string.IsNullOrWhiteSpace(Fusion) ? "fusion: a fusion strategy."
        : Kinds is { } kinds && (kinds.Count == 0 || kinds.Any(string.IsNullOrWhiteSpace)) ? "kinds: at least one kind, none blank; leave it out for every kind."
        : CrossLanguages is { } languages && (languages.Count > MaximumCrossLanguages || languages.Any(language => string.IsNullOrWhiteSpace(language) || language.Length > 35)) ? $"crossLanguages: up to {MaximumCrossLanguages} language tags."
        : MetadataFilter?.Problem() is { } filter ? $"metadataFilter.{filter}"
        : StructureBudget is < 64 or > 8192 ? "structureBudget: from 64 to 8192."
        : null;

    /// <summary>The most languages a question is translated into.</summary>
    public const int MaximumCrossLanguages = 8;

    /// <summary>The most candidates a retrieval ranks.</summary>
    public const int MaximumCandidates = 1024;
}

/// <summary>
/// The metadata filter of a retrieval (FR-RET-013; design document 06, section 4): <c>manual</c> conditions as given,
/// or conditions a model draws from the question over the datasets' metadata fields, <c>auto</c> over all of them and
/// <c>semi</c> over <see cref="Fields"/> alone.
/// </summary>
/// <param name="Mode"><c>manual</c>, <c>auto</c> or <c>semi</c>.</param>
/// <param name="Conditions">The conditions of the manual mode.</param>
/// <param name="Logic">How the conditions combine: <c>and</c> or <c>or</c>.</param>
/// <param name="Fields">The fields the semi-automatic mode may filter on.</param>
public sealed record MetadataFilterSettings(string Mode, IReadOnlyList<MetadataCondition>? Conditions = null, string Logic = "and", IReadOnlyList<string>? Fields = null)
{
    /// <summary>The modes.</summary>
    public static IReadOnlyList<string> Modes { get; } = ["manual", "auto", "semi"];

    /// <summary>The first problem, as <c>field: what is wrong</c>, or null.</summary>
    public string? Problem() =>
        !Modes.Contains(Mode, StringComparer.Ordinal) ? "mode: manual, auto or semi."
        : Logic is not ("and" or "or") ? "logic: and or or."
        : Mode == "manual" && Conditions is not { Count: > 0 } ? "conditions: at least one, in the manual mode."
        : Conditions?.Any(condition => string.IsNullOrWhiteSpace(condition.Key) || !MetadataCondition.Operators.Contains(condition.Operator, StringComparer.Ordinal)) == true ? $"conditions: each has a key and one of the operators {string.Join(", ", MetadataCondition.Operators)}."
        : Mode == "semi" && Fields is not { Count: > 0 } ? "fields: at least one, in the semi-automatic mode."
        : null;
}

/// <summary>A condition of a metadata filter.</summary>
/// <param name="Key">The metadata field.</param>
/// <param name="Operator">One of <see cref="Operators"/>.</param>
/// <param name="Value">The value compared with, a list for <c>in</c> and <c>not in</c>; none for <c>is empty</c> and <c>is not empty</c>.</param>
public sealed record MetadataCondition(string Key, string Operator, System.Text.Json.JsonElement? Value = null)
{
    /// <summary>The operators of design document 06, section 4.</summary>
    public static IReadOnlyList<string> Operators { get; } = ["=", "≠", "contains", "not contains", "starts with", "ends with", "in", "not in", ">", "≥", "<", "≤", "is empty", "is not empty"];
}

/// <summary>A turn of the conversation a question follows, for the multi-turn rewrite.</summary>
/// <param name="Role"><c>user</c> or <c>assistant</c>.</param>
/// <param name="Text">What was said.</param>
public sealed record RetrievalTurn(string Role, string Text);

/// <summary>A retrieval: a question over datasets of the current workspace.</summary>
/// <param name="Question">The question.</param>
/// <param name="Datasets">The datasets to search, at least one; all of one embedding model.</param>
public sealed record RetrievalRequest(string Question, IReadOnlyList<DatasetId> Datasets)
{
    /// <summary>The documents to restrict the search to; null for every document of the datasets (FR-RET-011).</summary>
    public IReadOnlyList<DocumentId>? Documents { get; init; }

    /// <summary>The settings.</summary>
    public RetrievalSettings Settings { get; init; } = RetrievalSettings.Default;

    /// <summary>How many ranked results to skip, for the pages after the first (FR-RET-017).</summary>
    public int Offset { get; init; }

    /// <summary>True to return what every step did (design document 06, section 1).</summary>
    public bool IncludeTrace { get; init; }

    /// <summary>The conversation's turns before the question, oldest first, for the multi-turn rewrite.</summary>
    public IReadOnlyList<RetrievalTurn>? History { get; init; }

    /// <summary>A retrieval template, <c>name@version</c> or <c>name</c> for the tenant's current version (L08, section 1); the request may only narrow it.</summary>
    public string? Template { get; init; }

    /// <summary>The strategy, without a template: <c>hybrid</c> when left out (L08, section 1).</summary>
    public string? Strategy { get; init; }

    /// <summary>The strategy's own settings, without a template; the strategy's defaults when left out.</summary>
    public System.Text.Json.JsonElement? StrategySettings { get; init; }

    /// <summary>When the retrieval must have answered by; the template's or the deployment's limit when sooner.</summary>
    public DateTimeOffset? Deadline { get; init; }
}

/// <summary>One result: a chunk with where it comes from and the parts of its relevance (FR-RET-016).</summary>
/// <param name="Id">The chunk's id.</param>
/// <param name="Kind">Its kind, as the index names it.</param>
/// <param name="Text">Its text.</param>
/// <param name="HighlightedText">Its text with the matched terms between <c>&lt;em&gt;</c> and <c>&lt;/em&gt;</c> and every other markup character escaped; null when highlighting is off.</param>
/// <param name="Document">Its document.</param>
/// <param name="DocumentName">The document's name.</param>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Pages">The pages it comes from.</param>
/// <param name="Positions">Where on those pages, as the parser gave them (JSON); null when the document has no layout.</param>
/// <param name="ImageRef">The blob key of its image, for a figure.</param>
/// <param name="HeadingPath">The headings above it.</param>
/// <param name="Metadata">The document's metadata (a JSON object); null when it has none.</param>
/// <param name="SourceUrl">Where the document came from, for one a connector or a crawl brought in.</param>
/// <param name="Relevance">Its final relevance.</param>
/// <param name="KeywordSimilarity">Its keyword similarity, from 0 to 1.</param>
/// <param name="SemanticSimilarity">Its vector similarity, from 0 to 1.</param>
/// <param name="FeatureBoost">What its rank features added.</param>
public sealed record RankedChunk(
    string Id,
    string Kind,
    string Text,
    string? HighlightedText,
    DocumentId Document,
    string DocumentName,
    DatasetId Dataset,
    IReadOnlyList<int> Pages,
    object? Positions,
    string? ImageRef,
    IReadOnlyList<string> HeadingPath,
    object? Metadata,
    Uri? SourceUrl,
    double Relevance,
    double KeywordSimilarity,
    double SemanticSimilarity,
    double FeatureBoost)
{
    /// <summary>How the result came beyond the search: <c>graph</c> for a chunk the graph expansion added, <c>structure</c> for one widened to its section, <c>entity</c> for one the graph strategy read through an entity; null otherwise.</summary>
    public string? Via { get; init; }

    /// <summary>For a chunk that came through an entity (<c>Via</c> is <c>entity</c>), the entity or the relation it is a source of, as words: "Annual leave approved by Manager" (C5.5).</summary>
    public string? ViaRelation { get; init; }

    /// <summary>A signed handle of the passage, which a host sends back to cite or read it again (L08, section 7).</summary>
    public string? Ref { get; init; }

    /// <summary>How a grading strategy, such as <c>corrective</c>, graded the passage; null when it was not graded.</summary>
    public ChunkGrade? Grade { get; init; }
}

/// <summary>How a passage was graded for a question (L08, section 5).</summary>
/// <param name="Grade"><c>relevant</c>, <c>partial</c> or <c>irrelevant</c>.</param>
/// <param name="Score">How well it helps, from 0 to 1.</param>
public sealed record ChunkGrade(string Grade, double Score)
{
    /// <summary>The sentences of a partial passage that help, by index from 0.</summary>
    public IReadOnlyList<int> Sentences { get; init; } = [];

    /// <summary>True when no model graded it, and its retrieval relevance stands in for the score.</summary>
    public bool Ungraded { get; init; }
}

/// <summary>What the results of one document add up to.</summary>
/// <param name="Document">The document.</param>
/// <param name="Name">Its name.</param>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Hits">How many of the ranked results are its chunks.</param>
/// <param name="BestScore">The highest relevance among them.</param>
public sealed record DocumentAggregate(DocumentId Document, string Name, DatasetId Dataset, int Hits, double BestScore);

/// <summary>What one step of the pipeline did.</summary>
/// <param name="Id">The step's id.</param>
/// <param name="Order">Its slot.</param>
/// <param name="DurationMs">How long it took, without the steps after it.</param>
/// <param name="Candidates">How many candidates there were when it handed on.</param>
/// <param name="Notes">What it reported, such as a fallback it took.</param>
public sealed record RetrievalTraceStep(string Id, int Order, double DurationMs, int Candidates, IReadOnlyList<string> Notes);

/// <summary>What every step of one retrieval did, for retrieval testing and telemetry.</summary>
/// <param name="Query">The query as analysed.</param>
/// <param name="Steps">The steps, in the order they ran.</param>
public sealed record RetrievalTrace(string Query, IReadOnlyList<RetrievalTraceStep> Steps);

/// <summary>What a retrieval found.</summary>
/// <param name="Chunks">The page of results asked for, best first.</param>
/// <param name="Documents">The documents of every ranked result, by best score.</param>
/// <param name="Total">How many results passed the threshold within the candidate window, over every page.</param>
/// <param name="Trace">What every step did, when it was asked for.</param>
public sealed record RetrievalResponse(IReadOnlyList<RankedChunk> Chunks, IReadOnlyList<DocumentAggregate> Documents, int Total, RetrievalTrace? Trace)
{
    /// <summary>The embedding model of the datasets searched, <c>model@instance@provider</c>, which citations embed answers with; null when none was resolved.</summary>
    public string? EmbeddingModel { get; init; }

    /// <summary>The strategy that answered (L08, section 1).</summary>
    public string Strategy { get; init; } = "hybrid";

    /// <summary>Whether the strategy finished its work, or stopped at a bound.</summary>
    public Completeness Completeness { get; init; } = Completeness.Complete;

    /// <summary>Who the retrieval was answered for, and whether the access lists were applied.</summary>
    public RetrievalIdentity? Identity { get; init; }

    /// <summary>The entities and relations the graph strategy used, as the caller may see them (C5.5).</summary>
    public GraphContext? Graph { get; init; }

    /// <summary>An answer the strategy produced itself, as a host's agentic retriever does (C5.7): the answer service keeps it and only checks its markers.</summary>
    public string? Answer { get; init; }
}

/// <summary>The part of a dataset's graph a retrieval used (L01, section 4.1).</summary>
/// <param name="Entities">The entities, rebuilt for the caller.</param>
/// <param name="Relations">The relations whose sources were read.</param>
public sealed record GraphContext(IReadOnlyList<PrismRag.Abstractions.Documents.GraphEntity> Entities, IReadOnlyList<PrismRag.Abstractions.Documents.GraphRelation> Relations);

/// <summary>Whether a strategy finished its work, or stopped at a bound (L01, section 3.1).</summary>
/// <param name="Partial">True when it stopped early.</param>
/// <param name="Bound">The bound it stopped at, such as <c>deadline</c>, <c>model-calls</c> or <c>rounds</c>; null when complete.</param>
public sealed record Completeness(bool Partial, string? Bound = null)
{
    /// <summary>The strategy finished its work.</summary>
    public static Completeness Complete { get; } = new(false);

    /// <summary>The strategy stopped at a bound.</summary>
    public static Completeness StoppedAt(string bound) => new(true, bound);
}

/// <summary>Who a retrieval was answered for (L01, section 4.1).</summary>
/// <param name="Kind">The principal's kind, such as <c>user</c>, <c>service</c> or <c>key</c>.</param>
/// <param name="Subject">The principal's subject.</param>
/// <param name="AccessApplied">Whether documents' access lists narrowed the results.</param>
public sealed record RetrievalIdentity(string Kind, string Subject, bool AccessApplied);
