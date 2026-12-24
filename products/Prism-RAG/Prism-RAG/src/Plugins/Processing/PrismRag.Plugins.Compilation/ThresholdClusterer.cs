namespace PrismRag.Plugins.Compilation;

/// <summary>
/// Groups vectors by similarity (design document 05, section 13.2, the tree): agglomerative, by the cosine of the groups'
/// centroids. Two groups are merged while they are at least as similar as the threshold, and further, the most similar
/// first, until there are no more groups than the target ratio of the vectors allows. A vector like no other stays alone
/// while the ratio allows it. The result depends only on the vectors and their order: groups are listed by their first
/// member, members in order, and ties go to the earlier pair.
/// </summary>
public sealed class ThresholdClusterer
{
    /// <summary>Creates a clusterer.</summary>
    /// <param name="threshold">The cosine similarity from which two groups are merged, from -1 to 1.</param>
    /// <param name="ratio">The most groups as a share of the vectors, above 0 and at most 1.</param>
    /// <exception cref="ArgumentOutOfRangeException">A setting is out of its range.</exception>
    public ThresholdClusterer(double threshold, double ratio)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(threshold, -1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(threshold, 1);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(ratio);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(ratio, 1);
        Threshold = threshold;
        Ratio = ratio;
    }

    /// <summary>The cosine similarity from which two groups are merged.</summary>
    public double Threshold { get; }

    /// <summary>The most groups as a share of the vectors.</summary>
    public double Ratio { get; }

    /// <summary>The most groups for a number of vectors: the ratio of them, rounded up, and at least one.</summary>
    public int MostGroups(int count) => Math.Max(1, (int)Math.Ceiling(count * Ratio));

    /// <summary>The groups of the vectors, as their indexes.</summary>
    public IReadOnlyList<IReadOnlyList<int>> Cluster(IReadOnlyList<float[]> vectors)
    {
        ArgumentNullException.ThrowIfNull(vectors);
        if (vectors.Count == 0)
        {
            return [];
        }

        var most = MostGroups(vectors.Count);
        var groups = vectors.Select((vector, index) => new Group([index], (float[])vector.Clone())).ToList();
        var similarity = new double[groups.Count][];
        for (var row = 0; row < groups.Count; row++)
        {
            similarity[row] = new double[groups.Count];
        }

        for (var i = 0; i < groups.Count; i++)
        {
            for (var j = i + 1; j < groups.Count; j++)
            {
                similarity[i][j] = Cosine(groups[i].Sum, groups[j].Sum);
            }
        }

        var alive = Enumerable.Range(0, groups.Count).ToList();
        while (alive.Count > 1)
        {
            var (best, first, second) = (double.NegativeInfinity, -1, -1);
            for (var a = 0; a < alive.Count; a++)
            {
                for (var b = a + 1; b < alive.Count; b++)
                {
                    var value = similarity[alive[a]][alive[b]];
                    if (value > best)
                    {
                        (best, first, second) = (value, alive[a], alive[b]);
                    }
                }
            }

            if (best < Threshold && alive.Count <= most)
            {
                break;
            }

            // The later group joins the earlier one, whose centroid is the sum of both.
            var into = groups[first];
            var from = groups[second];
            into.Members.AddRange(from.Members);
            for (var dimension = 0; dimension < into.Sum.Length && dimension < from.Sum.Length; dimension++)
            {
                into.Sum[dimension] += from.Sum[dimension];
            }

            alive.Remove(second);
            foreach (var other in alive.Where(other => other != first))
            {
                var value = Cosine(into.Sum, groups[other].Sum);
                if (other < first)
                {
                    similarity[other][first] = value;
                }
                else
                {
                    similarity[first][other] = value;
                }
            }
        }

        return [.. alive.Select(index => groups[index].Members.Order().ToList()).OrderBy(members => members[0])];
    }

    /// <summary>The cosine of two vectors; 0 when either has no length.</summary>
    public static double Cosine(float[] left, float[] right)
    {
        ArgumentNullException.ThrowIfNull(left);
        ArgumentNullException.ThrowIfNull(right);
        double dot = 0, leftLength = 0, rightLength = 0;
        for (var index = 0; index < left.Length && index < right.Length; index++)
        {
            dot += left[index] * (double)right[index];
            leftLength += left[index] * (double)left[index];
            rightLength += right[index] * (double)right[index];
        }

        return leftLength == 0 || rightLength == 0 ? 0 : dot / Math.Sqrt(leftLength * rightLength);
    }

    private sealed record Group(List<int> Members, float[] Sum);
}
