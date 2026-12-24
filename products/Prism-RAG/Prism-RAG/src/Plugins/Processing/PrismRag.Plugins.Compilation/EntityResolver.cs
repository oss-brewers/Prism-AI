using System.Text;
using Microsoft.Extensions.AI;

namespace PrismRag.Plugins.Compilation;

/// <summary>An entity as the model extracted it from some chunks.</summary>
/// <param name="Name">Its name as written.</param>
/// <param name="Type">Its type, one of the entity specification's.</param>
/// <param name="Description">What the chunks say of it.</param>
/// <param name="Sources">The chunks it was found in.</param>
public sealed record ExtractedEntity(string Name, string Type, string Description, IReadOnlyList<string> Sources);

/// <summary>One entity after resolution: the mentions of it merged.</summary>
/// <param name="Key">Its stable key, from its type and its canonical name.</param>
/// <param name="Name">Its canonical name: the one written most often, the first on a tie.</param>
/// <param name="Type">Its type.</param>
/// <param name="Description">Its descriptions merged, each sentence once.</param>
/// <param name="Sources">The chunks of all its mentions, in the order they were found.</param>
/// <param name="Aliases">Every name it was written with.</param>
public sealed record ResolvedEntity(string Key, string Name, string Type, string Description, IReadOnlyList<string> Sources, IReadOnlyList<string> Aliases);

/// <summary>
/// Resolves the mentions of entities into entities (design document 05, section 13.2, the graph): mentions of one type
/// whose names are the same once normalised (case, punctuation, spaces and a leading article aside) are one entity; with
/// an embedding model, so are those of one type whose names are at least as similar as the threshold. Entities of
/// different types are never merged. Descriptions are merged sentence by sentence without repeats.
/// </summary>
public sealed class EntityResolver
{
    /// <summary>Creates a resolver.</summary>
    /// <param name="similarity">The cosine similarity of names from which two entities of a type are one, from 0 to 1.</param>
    /// <exception cref="ArgumentOutOfRangeException">The similarity is out of its range.</exception>
    public EntityResolver(double similarity = 0.92)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(similarity);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(similarity, 1);
        Similarity = similarity;
    }

    /// <summary>The similarity of names from which two entities of a type are one.</summary>
    public double Similarity { get; }

    /// <summary>A name as entities are compared: upper case, letters and digits, single spaces, no leading article.</summary>
    public static string Normalise(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var text = new StringBuilder(name.Length);
        foreach (var character in name.ToUpperInvariant())
        {
            text.Append(char.IsLetterOrDigit(character) ? character : ' ');
        }

        var words = text.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
        if (words.Count > 1 && words[0] is "THE" or "A" or "AN")
        {
            words.RemoveAt(0);
        }

        return string.Join(' ', words);
    }

    /// <summary>The key of an entity of a type and name.</summary>
    public static string KeyOf(string type, string name) => $"entity/{Normalise(type).Replace(' ', '_')}/{CompilerCalls.KeyOf(Normalise(name))}";

    /// <summary>The entities the mentions are of, in the order they were first mentioned.</summary>
    public async Task<IReadOnlyList<ResolvedEntity>> ResolveAsync(IEnumerable<ExtractedEntity> mentions, IEmbeddingGenerator<string, Embedding<float>>? embeddings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(mentions);
        var groups = new List<List<ExtractedEntity>>();
        var byName = new Dictionary<(string Type, string Name), List<ExtractedEntity>>();
        foreach (var mention in mentions.Where(mention => Normalise(mention.Name).Length > 0))
        {
            var key = (Normalise(mention.Type), Normalise(mention.Name));
            if (!byName.TryGetValue(key, out var group))
            {
                group = [];
                byName[key] = group;
                groups.Add(group);
            }

            group.Add(mention);
        }

        if (embeddings is not null && groups.Count > 1)
        {
            var vectors = await CompilerCalls.EmbedAsync(embeddings, [.. groups.Select(group => Canonical(group))], cancellationToken).ConfigureAwait(false);
            var kept = new List<(List<ExtractedEntity> Group, float[] Vector)>();
            for (var index = 0; index < groups.Count; index++)
            {
                var type = Normalise(groups[index][0].Type);
                if (kept.FirstOrDefault(other => Normalise(other.Group[0].Type) == type && ThresholdClusterer.Cosine(other.Vector, vectors[index]) >= Similarity) is { Group: { } same })
                {
                    same.AddRange(groups[index]);
                }
                else
                {
                    kept.Add((groups[index], vectors[index]));
                }
            }

            groups = [.. kept.Select(entry => entry.Group)];
        }

        return [.. groups.Select(Resolve)];
    }

    private static ResolvedEntity Resolve(List<ExtractedEntity> group)
    {
        var name = Canonical(group);
        var type = group[0].Type.Trim();
        return new ResolvedEntity(
            KeyOf(type, name),
            name,
            type,
            MergeDescriptions(group.Select(mention => mention.Description)),
            [.. group.SelectMany(mention => mention.Sources).Distinct(StringComparer.Ordinal)],
            [.. group.Select(mention => mention.Name.Trim()).Distinct(StringComparer.Ordinal)]);
    }

    private static string Canonical(List<ExtractedEntity> group) =>
        group.Select(mention => mention.Name.Trim()).GroupBy(name => name, StringComparer.Ordinal).OrderByDescending(names => names.Count()).First().Key;

    /// <summary>Descriptions joined, each sentence once: sentences the same but for case and spaces are one.</summary>
    public static string MergeDescriptions(IEnumerable<string> descriptions)
    {
        ArgumentNullException.ThrowIfNull(descriptions);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var sentences = new List<string>();
        foreach (var description in descriptions)
        {
            foreach (var sentence in (description ?? string.Empty).Split(['.', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                if (seen.Add(Normalise(sentence)))
                {
                    sentences.Add(sentence + ".");
                }
            }
        }

        return string.Join(' ', sentences);
    }
}
