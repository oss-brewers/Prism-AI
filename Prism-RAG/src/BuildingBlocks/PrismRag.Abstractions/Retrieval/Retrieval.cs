using System.Diagnostics.CodeAnalysis;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Security;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Retrieval;

/// <summary>
/// The part of the retrieval context that a plugin step may read and change. The retrieval module keeps its
/// own, larger state beside it; this is the stable surface.
/// </summary>
public sealed class RetrievalContext
{
    /// <summary>Creates the context of one retrieval.</summary>
    public RetrievalContext(WorkspaceId workspace, string question)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(question);
        if (workspace.IsEmpty)
        {
            throw new ArgumentException("A retrieval needs a workspace.", nameof(workspace));
        }

        Workspace = workspace;
        Question = question;
        Query = question;
    }

    /// <summary>The workspace the retrieval runs in.</summary>
    public WorkspaceId Workspace { get; }

    /// <summary>The question as it was asked.</summary>
    public string Question { get; }

    /// <summary>The user who asked, when there is one.</summary>
    public UserId? User { get; init; }

    /// <summary>The workspace and datasets to search. The scope step sets it; a later step never widens it.</summary>
    public IndexScope? Scope { get; set; }

    /// <summary>The working query, which rewriting and expansion steps change.</summary>
    public string Query { get; set; }

    /// <summary>The filter every candidate must pass.</summary>
    public Filter? Filter { get; set; }

    /// <summary>The embedding of the working query. Empty until the recall step computes it.</summary>
    public ReadOnlyMemory<float> QueryVector { get; set; }

    /// <summary>The candidates recall found. Ranking steps reorder and trim this list.</summary>
    public IList<SearchHit> Candidates { get; } = [];

    /// <summary>Values steps hand to one another, by a key that starts with the id of the step that wrote it.</summary>
    public IDictionary<string, object?> Items { get; } = new Dictionary<string, object?>(StringComparer.Ordinal);
}

/// <summary>The rest of the retrieval pipeline, as seen from one step.</summary>
/// <param name="context">The context of the retrieval.</param>
/// <param name="cancellationToken">Cancels the retrieval.</param>
/// <returns>A task that completes when the rest of the pipeline has run.</returns>
public delegate Task RetrievalDelegate(RetrievalContext context, CancellationToken cancellationToken);

/// <summary>
/// A step of the retrieval pipeline. Steps run in order; each does its work and calls the next, or does not,
/// to end the retrieval early.
/// </summary>
public interface IRetrievalStep
{
    /// <summary>The id of the step.</summary>
    string Id { get; }

    /// <summary>
    /// Where the step runs. The built-in steps hold the slots 100, 200 and so on up to 1100; a plugin picks
    /// a number between two of them.
    /// </summary>
    int Order { get; }

    /// <summary>Runs the step.</summary>
    Task InvokeAsync(RetrievalContext context, RetrievalDelegate next, CancellationToken cancellationToken);
}

/// <summary>The hits of one query leg, best first.</summary>
/// <param name="Source">The leg: <c>lexical</c>, <c>dense</c> or <c>sparse</c>.</param>
/// <param name="Hits">The hits, best first.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record RankedList(string Source, IReadOnlyList<SearchHit> Hits)
{
    /// <summary>The lexical leg.</summary>
    public const string Lexical = "lexical";

    /// <summary>The dense leg.</summary>
    public const string Dense = "dense";

    /// <summary>The sparse leg.</summary>
    public const string Sparse = "sparse";
}

/// <summary>A record after fusion.</summary>
/// <param name="Record">The record.</param>
/// <param name="Score">The fused score.</param>
/// <param name="SourceScores">The score each leg gave it, by the name of the leg.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record FusedHit(IndexRecord Record, double Score, IReadOnlyDictionary<string, double> SourceScores);

/// <summary>Combines the hits of several query legs into one ranking. The platform uses it when the store cannot fuse.</summary>
public interface IFusionStrategy
{
    /// <summary>The id of the strategy, for example <c>weighted-sum</c> or <c>rrf</c>.</summary>
    string Id { get; }

    /// <summary>Fuses the lists into one, best first.</summary>
    IReadOnlyList<FusedHit> Fuse(IReadOnlyList<RankedList> lists, FusionSpec spec);
}

/// <summary>What a web search provider is.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record WebSearchDescriptor
{
    /// <summary>The id of the provider.</summary>
    public required string Id { get; init; }

    /// <summary>The name shown to users.</summary>
    public required string DisplayName { get; init; }

    /// <summary>The schema of its settings.</summary>
    public JsonSchemaDocument SettingsSchema { get; init; } = JsonSchemaDocument.Empty;

    /// <summary>True when it needs an API key.</summary>
    public bool RequiresCredential { get; init; } = true;
}

/// <summary>A web search.</summary>
/// <param name="Query">What to search for.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record WebSearchRequest(string Query)
{
    /// <summary>The most results to return.</summary>
    public int MaximumResults { get; init; } = 10;

    /// <summary>The language to prefer.</summary>
    public string? Language { get; init; }

    /// <summary>The region to prefer.</summary>
    public string? Region { get; init; }

    /// <summary>True to fetch the page text of each result, when the provider can.</summary>
    public bool IncludeContent { get; init; }

    /// <summary>The reference to the API key.</summary>
    public SecretRef? Credential { get; init; }

    /// <summary>A key the caller revealed for this one search, such as a tool's credential; used in place of <see cref="Credential"/>.</summary>
    public string? ApiKey { get; init; }
}

/// <summary>One result of a web search.</summary>
/// <param name="Title">The title of the page.</param>
/// <param name="Url">Its address.</param>
/// <param name="Snippet">The extract the provider returned.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record WebResult(string Title, Uri Url, string Snippet)
{
    /// <summary>The page text, when it was asked for and the provider returned it.</summary>
    public string? Content { get; init; }

    /// <summary>When the page was published, when the provider says.</summary>
    public DateTimeOffset? PublishedAt { get; init; }

    /// <summary>The provider's own relevance score.</summary>
    public double? Score { get; init; }
}

/// <summary>Searches the web.</summary>
public interface IWebSearchProvider
{
    /// <summary>What the provider is.</summary>
    WebSearchDescriptor Descriptor { get; }

    /// <summary>Searches, and returns the results best first.</summary>
    Task<IReadOnlyList<WebResult>> SearchAsync(WebSearchRequest request, CancellationToken cancellationToken);
}
