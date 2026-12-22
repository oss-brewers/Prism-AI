using System.Diagnostics.CodeAnalysis;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Documents;

/// <summary>A tagged chunk of a tag-source dataset, near a text.</summary>
/// <param name="Text">The chunk's text.</param>
/// <param name="Tags">Its tags.</param>
/// <param name="Similarity">How similar it is to the text, from 0 to 1.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record TaggedExample(string Text, IReadOnlyList<string> Tags, double Similarity);

/// <summary>
/// The tag set of a tag-source dataset (FR-DS-010) as auto-tagging and query tagging read it (FR-ENR-003, FR-RET-009): the
/// tagged chunks nearest a text, and every tag of the set. Both are confined to the current workspace.
/// </summary>
public interface ITagExamples
{
    /// <summary>The tagged chunks of the tag source nearest the text, the nearest first; none without a tag source or examples.</summary>
    Task<IReadOnlyList<TaggedExample>> NearestAsync(DatasetId tagSource, string text, int count, CancellationToken cancellationToken);

    /// <summary>The tags of the tag set, the most used first.</summary>
    Task<IReadOnlyList<string>> TagsAsync(DatasetId tagSource, CancellationToken cancellationToken);
}

/// <summary>The weighted vote of tagged examples, which auto-tagging and query tagging share.</summary>
public static class TagVote
{
    /// <summary>
    /// The tags of the examples weighted by their similarity, normalised so that they sum to 1, the heaviest first, at most
    /// <paramref name="count"/>; none without examples.
    /// </summary>
    public static IReadOnlyList<KeyValuePair<string, double>> Of(IReadOnlyList<TaggedExample> examples, int count)
    {
        ArgumentNullException.ThrowIfNull(examples);
        var weights = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var example in examples.Where(example => example.Similarity > 0))
        {
            foreach (var tag in example.Tags.Where(tag => !string.IsNullOrWhiteSpace(tag)).Distinct(StringComparer.Ordinal))
            {
                weights[tag] = weights.GetValueOrDefault(tag) + example.Similarity;
            }
        }

        var chosen = weights.OrderByDescending(entry => entry.Value).ThenBy(entry => entry.Key, StringComparer.Ordinal).Take(Math.Max(count, 0)).ToList();
        var total = chosen.Sum(entry => entry.Value);
        return total <= 0 ? [] : [.. chosen.Select(entry => KeyValuePair.Create(entry.Key, Math.Round(entry.Value / total, 6)))];
    }
}
