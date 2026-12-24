using PrismRag.LoadTests.Harness;

namespace PrismRag.LoadTests.HarnessTests;

[Trait("Category", "Unit")]
public sealed class LatencyHistogramTests
{
    [Fact]
    public void Percentiles_of_a_uniform_spread__are_within_one_per_cent()
    {
        var histogram = new LatencyHistogram();
        for (var milliseconds = 1; milliseconds <= 1_000; milliseconds++)
        {
            histogram.Record(TimeSpan.FromMilliseconds(milliseconds));
        }

        histogram.Count.Should().Be(1_000);
        histogram.Percentile(50).Should().BeApproximately(500, 5.1);
        histogram.Percentile(95).Should().BeApproximately(950, 9.6);
        histogram.Percentile(99).Should().BeApproximately(990, 10);
        histogram.Maximum.Should().BeApproximately(1_000, 10.1);
        histogram.Mean.Should().BeApproximately(500.5, 0.01);
    }

    [Fact]
    public void One_value__is_every_percentile()
    {
        var histogram = new LatencyHistogram();
        histogram.Record(TimeSpan.FromMilliseconds(42));

        histogram.Percentile(1).Should().BeApproximately(42, 0.43);
        histogram.Percentile(99.9).Should().BeApproximately(42, 0.43);
    }

    [Fact]
    public void An_empty_histogram__has_no_percentile()
    {
        var histogram = new LatencyHistogram();

        histogram.Invoking(empty => empty.Percentile(50)).Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Values_beyond_the_range__are_kept_at_its_ends()
    {
        var histogram = new LatencyHistogram();
        histogram.Record(TimeSpan.Zero);
        histogram.Record(TimeSpan.FromDays(3));

        histogram.Count.Should().Be(2);
        histogram.Percentile(1).Should().BeLessThan(0.02);
        histogram.Percentile(100).Should().BeGreaterThan(3_600_000);
    }

    [Fact]
    public async Task Recording_from_many_threads__counts_every_value()
    {
        var histogram = new LatencyHistogram();
        await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => Task.Run(() =>
        {
            for (var index = 0; index < 10_000; index++)
            {
                histogram.Record(TimeSpan.FromMilliseconds(index % 100));
            }
        })));

        histogram.Count.Should().Be(80_000);
    }

    [Fact]
    public void Merging__adds_the_counts()
    {
        var first = new LatencyHistogram();
        var second = new LatencyHistogram();
        first.Record(TimeSpan.FromMilliseconds(10));
        second.Record(TimeSpan.FromMilliseconds(1_000));

        first.Add(second);

        first.Count.Should().Be(2);
        first.Percentile(100).Should().BeApproximately(1_000, 10.1);
    }
}
