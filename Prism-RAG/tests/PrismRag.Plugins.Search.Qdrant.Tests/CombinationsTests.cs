namespace PrismRag.Plugins.Search.Qdrant.Tests;

/// <summary>
/// The count that decides whether Qdrant matches a share of the terms itself or the store does (D-R1-94): exact within
/// the bound, past it as soon as it passes it, and never an overflow.
/// </summary>
[Trait("Category", "Unit")]
public sealed class CombinationsTests
{
    [Theory]
    [InlineData(5, 0, 1)]
    [InlineData(5, 5, 1)]
    [InlineData(5, 1, 5)]
    [InlineData(5, 2, 10)]
    [InlineData(16, 5, 4_368)]
    [InlineData(10, 9, 10)]
    [InlineData(3, 4, 0)]
    public void Within_the_bound__the_count_is_exact(int n, int k, long expected) =>
        QdrantSearchIndex.Combinations(n, k, QdrantSearchIndex.MaximumMinShouldCombinations).Should().Be(expected);

    [Theory]
    [InlineData(30, 9)]
    [InlineData(24, 8)]
    [InlineData(200, 100)]
    [InlineData(int.MaxValue, 3)]
    public void Past_the_bound__the_count_stops_there_without_overflowing(int n, int k) =>
        QdrantSearchIndex.Combinations(n, k, QdrantSearchIndex.MaximumMinShouldCombinations).Should().BeGreaterThan(QdrantSearchIndex.MaximumMinShouldCombinations).And.BeLessThan(long.MaxValue / 2);
}
