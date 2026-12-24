using System.Text.Json;
using Prism.Agents.Internal;

namespace Prism.Agents.Knowledge;

/// <summary>A passage that reached the model in a run (design 07, section 6.6; CTX-7): its number in the run, which the model cites as
/// <c>[n]</c>, and everything the knowledge source said about where it came from: the dataset, the document and its name, the chunk, the pages
/// or positions, the score and the address of the document. The run's source registry gives the number, so that a passage keeps one number
/// whichever step, provider or tool supplied it. Equal by value.</summary>
/// <param name="Number">The passage's number in the run, from 1.</param>
/// <param name="Dataset">The dataset.</param>
/// <param name="Document">The document.</param>
/// <param name="DocumentName">The document's name, a title to show.</param>
/// <param name="Chunk">The chunk.</param>
/// <param name="Pages">The pages it comes from; none for a format without pages.</param>
/// <param name="Positions">Where on those pages, as the source gave it; none when the document has no layout.</param>
/// <param name="Score">Its relevance as the source ranked it; 0 for a passage read in order.</param>
/// <param name="Url">Where the document came from, for one a connector or a crawl brought in.</param>
public sealed record SourceReference(int Number, string Dataset, string Document, string? DocumentName, string Chunk, IReadOnlyList<int> Pages,
    JsonElement? Positions, double Score, Uri? Url)
{
    private readonly IReadOnlyList<int> _pages = Frozen.List(Pages);

    /// <summary>The pages it comes from; none for a format without pages.</summary>
    public IReadOnlyList<int> Pages { get => _pages; init => _pages = Frozen.List(value); }

    /// <summary>The step whose provider or tool first supplied it.</summary>
    public int Step { get; init; }

    /// <summary>What supplied it first: a context provider's key or a tool's name.</summary>
    public string? Origin { get; init; }

    /// <inheritdoc />
    public bool Equals(SourceReference? other) =>
        other is not null && Number == other.Number && Step == other.Step && Score.Equals(other.Score)
        && string.Equals(Dataset, other.Dataset, StringComparison.Ordinal) && string.Equals(Document, other.Document, StringComparison.Ordinal)
        && string.Equals(DocumentName, other.DocumentName, StringComparison.Ordinal) && string.Equals(Chunk, other.Chunk, StringComparison.Ordinal)
        && string.Equals(Origin, other.Origin, StringComparison.Ordinal) && Equals(Url, other.Url) && Pages.SequenceEqual(other.Pages)
        && string.Equals(Positions?.GetRawText(), other.Positions?.GetRawText(), StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Number, Dataset, Document, Chunk);
}

/// <summary>A passage that a provider or a tool hands to the run's source registry, before it has a number (design 07, section 6.6).</summary>
/// <param name="Dataset">The dataset.</param>
/// <param name="Document">The document.</param>
/// <param name="Chunk">The chunk.</param>
public sealed record SourcePassage(string Dataset, string Document, string Chunk)
{
    private readonly IReadOnlyList<int> _pages = [];

    /// <summary>The document's name, a title to show.</summary>
    public string? DocumentName { get; init; }

    /// <summary>The pages it comes from.</summary>
    public IReadOnlyList<int> Pages { get => _pages; init => _pages = Frozen.List(value); }

    /// <summary>Where on those pages, as the source gave it.</summary>
    public JsonElement? Positions { get; init; }

    /// <summary>Its relevance as the source ranked it.</summary>
    public double Score { get; init; }

    /// <summary>Where the document came from.</summary>
    public Uri? Url { get; init; }

    /// <inheritdoc />
    public bool Equals(SourcePassage? other) =>
        other is not null && string.Equals(Dataset, other.Dataset, StringComparison.Ordinal) && string.Equals(Document, other.Document, StringComparison.Ordinal)
        && string.Equals(Chunk, other.Chunk, StringComparison.Ordinal) && string.Equals(DocumentName, other.DocumentName, StringComparison.Ordinal)
        && Pages.SequenceEqual(other.Pages) && Score.Equals(other.Score) && Equals(Url, other.Url)
        && string.Equals(Positions?.GetRawText(), other.Positions?.GetRawText(), StringComparison.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Dataset, Document, Chunk);
}

/// <summary>A document that a provider or a tool showed the model, by a passage or as a row of a listing: the documents a later call of the
/// same run may name (design 07, section 6.5).</summary>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Document">The document.</param>
public sealed record SourceDocument(string Dataset, string Document);
