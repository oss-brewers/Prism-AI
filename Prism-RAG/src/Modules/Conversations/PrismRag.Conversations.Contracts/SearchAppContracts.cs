using System.Diagnostics.CodeAnalysis;
using PrismRag.Retrieval.Contracts;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Conversations.Contracts;

/// <summary>The stable codes of the search apps' errors.</summary>
public static class SearchAppErrors
{
    /// <summary>No such search app, or the caller cannot see it.</summary>
    public const string NotFound = "search_app.not_found";

    /// <summary>A field of a search app or a search is wrong; <c>errors</c> names it.</summary>
    public const string Invalid = "search_app.invalid";

    /// <summary>No public search app has this id, or the embed token does not open it (FR-SRCH-004).</summary>
    public const string NotPublic = "search_app.not_public";
}

/// <summary>The kind of resource of a search app, by which a route asks for its permission.</summary>
public static class SearchAppResources
{
    /// <summary>A search app, as permissions and embed tokens name it.</summary>
    public const string SearchApp = "search_app";

    /// <summary>The route value that names a search app.</summary>
    public const string RouteValue = "searchAppId";
}

/// <summary>The generated features of a search app (FR-SRCH-002), each on or off on its own.</summary>
/// <param name="Summary">An answer from the top results, with citations.</param>
/// <param name="Related">Five related searches.</param>
/// <param name="MindMap">A mind map of the query and the results' headings.</param>
public sealed record SearchFeatures(bool Summary = false, bool Related = false, bool MindMap = false)
{
    /// <summary>Whether any feature is on, which needs a chat model.</summary>
    public bool Any => Summary || Related || MindMap;
}

/// <summary>A search app as it is created or replaced (FR-SRCH-001, FR-SRCH-002).</summary>
/// <param name="Name">Its name.</param>
public sealed record SearchAppRequest(string Name)
{
    /// <summary>What it is for.</summary>
    public string? Description { get; init; }

    /// <summary>The datasets it searches; at least one.</summary>
    public IReadOnlyList<DatasetId>? Datasets { get; init; }

    /// <summary>The retrieval settings: metadata filter, similarity threshold, keyword weight, rerank candidates and model, and the rest; the defaults when left out.</summary>
    public RetrievalSettings? Retrieval { get; init; }

    /// <summary>The chat model of the generated features, as <c>model@instance@provider</c>; required when a feature is on.</summary>
    public string? ChatModel { get; init; }

    /// <summary>The temperature of the generated features, from 0 to 2; 0.2 when left out.</summary>
    public double? Temperature { get; init; }

    /// <summary>The generated features; all off when left out.</summary>
    public SearchFeatures? Features { get; init; }

    /// <summary><c>private</c> or <c>workspace</c>; a new app's is private and an app's own is kept when left out.</summary>
    public string? SharingScope { get; init; }
}

/// <summary>A search app.</summary>
/// <param name="Id">Its id.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Datasets">The datasets it searches.</param>
/// <param name="Retrieval">Its retrieval settings.</param>
/// <param name="ChatModel">The chat model of its generated features.</param>
/// <param name="Temperature">Their temperature.</param>
/// <param name="Features">Its generated features.</param>
/// <param name="SharingScope"><c>private</c> or <c>workspace</c>.</param>
/// <param name="Public">Whether its public page and widget are open to embed tokens.</param>
/// <param name="OwnerUserId">Who created it.</param>
/// <param name="CreatedAt">When it was created.</param>
/// <param name="UpdatedAt">When its settings last changed.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SearchAppDto(
    Guid Id,
    string Name,
    string? Description,
    IReadOnlyList<DatasetId> Datasets,
    RetrievalSettings Retrieval,
    string? ChatModel,
    double Temperature,
    SearchFeatures Features,
    string SharingScope,
    bool Public,
    UserId OwnerUserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>A search (FR-SRCH-003).</summary>
/// <param name="Query">What to look for.</param>
public sealed record SearchQueryRequest(string Query)
{
    /// <summary>Only the results of these documents.</summary>
    public IReadOnlyList<DocumentId>? Documents { get; init; }

    /// <summary>The page of results, from 1.</summary>
    public int? Page { get; init; }

    /// <summary>How many results a page holds, 1 to 50; the app's top N when left out.</summary>
    public int? PageSize { get; init; }

    /// <summary>The features to generate, which the app must have on; every feature it has on when left out. The first page only.</summary>
    public SearchFeatures? Features { get; init; }
}

/// <summary>Whether a search app is open to the public.</summary>
/// <param name="Public">True to open its page and widget to embed tokens.</param>
public sealed record SearchAppPublishSettingsDto(bool Public);

/// <summary>A request to issue an embed token for a search app.</summary>
/// <param name="AllowedOrigins">The origins of the pages that embed it.</param>
/// <param name="ExpiresAt">When the token stops working.</param>
public sealed record IssueSearchAppEmbedTokenRequest(IReadOnlyList<string> AllowedOrigins, DateTimeOffset ExpiresAt);

/// <summary>A public search app as its page and widget show it.</summary>
/// <param name="Id">The app.</param>
/// <param name="Name">Its name.</param>
/// <param name="Description">What it is for.</param>
/// <param name="Features">Its generated features.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record PublicSearchAppDto(Guid Id, string Name, string? Description, SearchFeatures Features);

/// <summary>The types of the events a search streams, one section after another (design document 06, section 16).</summary>
public static class SearchEvents
{
    /// <summary>The ranked results of the page, grouped by document.</summary>
    public const string Results = "results";

    /// <summary>A piece of the summary as the model writes it.</summary>
    public const string SummaryDelta = "summary.delta";

    /// <summary>The summary, with its citations.</summary>
    public const string SummaryCompleted = "summary.completed";

    /// <summary>The related searches.</summary>
    public const string Related = "related";

    /// <summary>The mind map.</summary>
    public const string MindMap = "mindmap";

    /// <summary>A generated section that failed; the others go on.</summary>
    public const string SectionFailed = "section.failed";

    /// <summary>The end of the search.</summary>
    public const string Done = "done";
}

/// <summary>A result of a search: a chunk, with its text highlighted where the query matched.</summary>
/// <param name="ChunkId">The chunk.</param>
/// <param name="Document">Its document.</param>
/// <param name="DocumentName">The document's name.</param>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Text">Its text.</param>
/// <param name="Highlighted">Its text with the matches between <c>&lt;em&gt;</c> and <c>&lt;/em&gt;</c>, every other markup character escaped; null without highlighting.</param>
/// <param name="Pages">The pages it comes from.</param>
/// <param name="Positions">Where on them (JSON), for the preview at the matched position.</param>
/// <param name="Score">Its relevance.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SearchHitDto(string ChunkId, DocumentId? Document, string? DocumentName, DatasetId? Dataset, string Text, string? Highlighted, IReadOnlyList<int> Pages, object? Positions, double Score);

/// <summary>A document of a search's results.</summary>
/// <param name="Document">The document.</param>
/// <param name="Name">Its name.</param>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Hits">How many results are its chunks.</param>
/// <param name="BestScore">The best of their scores.</param>
/// <param name="Results">Its results on the page, the best first.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SearchDocumentDto(DocumentId Document, string Name, DatasetId Dataset, int Hits, double BestScore, IReadOnlyList<SearchHitDto> Results);

/// <summary>A node of a search's mind map.</summary>
/// <param name="Label">Its label.</param>
/// <param name="Children">Its children.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record MindMapNodeDto(string Label, IReadOnlyList<MindMapNodeDto> Children);

/// <summary>An event of a search; each type carries the fields its section has.</summary>
public sealed record SearchEvent
{
    /// <summary>The results of the page, grouped by document, the best document first (<c>results</c>).</summary>
    public IReadOnlyList<SearchDocumentDto>? Documents { get; init; }

    /// <summary>The documents of every page, for the document filter (<c>results</c>).</summary>
    public IReadOnlyList<SearchDocumentDto>? AllDocuments { get; init; }

    /// <summary>How many results matched (<c>results</c>).</summary>
    public int? Total { get; init; }

    /// <summary>The page (<c>results</c>).</summary>
    public int? Page { get; init; }

    /// <summary>A piece of the summary, or the whole summary with its <c>[n]</c> markers (<c>summary.delta</c>, <c>summary.completed</c>).</summary>
    public string? Text { get; init; }

    /// <summary>The summary's cited spans (<c>summary.completed</c>).</summary>
    public IReadOnlyList<CitationSpan>? Citations { get; init; }

    /// <summary>The sources the summary cites (<c>summary.completed</c>).</summary>
    public IReadOnlyList<SourceRef>? Sources { get; init; }

    /// <summary>The related searches (<c>related</c>).</summary>
    public IReadOnlyList<string>? Queries { get; init; }

    /// <summary>The mind map's root (<c>mindmap</c>).</summary>
    public MindMapNodeDto? MindMap { get; init; }

    /// <summary>The section that failed: <c>summary</c>, <c>related</c> or <c>mindmap</c> (<c>section.failed</c>).</summary>
    public string? Section { get; init; }

    /// <summary>Why it failed (<c>section.failed</c>).</summary>
    public string? Code { get; init; }

    /// <summary>What went wrong (<c>section.failed</c>).</summary>
    public string? Detail { get; init; }
}
