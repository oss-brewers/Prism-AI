using PrismRag.LoadTests.Harness;

namespace PrismRag.LoadTests.HarnessTests;

[Trait("Category", "Unit")]
public sealed class TrendTests
{
    private static readonly TimeSpan _interval = TimeSpan.FromMinutes(1);

    [Fact]
    public void A_flat_series_with_noise__has_no_upward_trend()
    {
        var random = new Random(3);
        var samples = Series(240, minute => 500 + random.Next(-20, 21));

        var verdict = Trend.Evaluate(samples);

        verdict.RelativeGrowth.Should().BeLessThan(0.02);
        verdict.Rising(0.10).Should().BeFalse();
    }

    [Fact]
    public void A_steady_leak__is_an_upward_trend()
    {
        // 500 MiB growing by half a MiB a minute: 120 MiB over four hours.
        var verdict = Trend.Evaluate(Series(240, minute => 500 + (minute * 0.5)));

        verdict.SlopePerHour.Should().BeApproximately(30, 0.01);
        verdict.RelativeGrowth.Should().BeGreaterThan(0.10);
        verdict.Rising(0.10).Should().BeTrue();
    }

    [Fact]
    public void The_warm_up__is_left_out()
    {
        // The heap fills in the first fifth of the run, then stays where it is.
        var verdict = Trend.Evaluate(Series(100, minute => minute < 20 ? 100 + (minute * 20) : 500));

        verdict.Samples.Should().Be(80);
        verdict.Rising(0.10).Should().BeFalse();
    }

    [Fact]
    public void Too_few_samples__are_no_verdict()
    {
        var evaluate = () => Trend.Evaluate(Series(3, _ => 1));

        evaluate.Should().Throw<InvalidOperationException>();
    }

    [Fact]
    public void Least_squares__finds_the_slope_of_a_line()
    {
        Trend.Slope([(0, 1), (1, 3), (2, 5), (3, 7)]).Should().BeApproximately(2, 1e-9);
        Trend.Slope([(0, 4), (1, 4), (2, 4)]).Should().Be(0);
    }

    private static List<(TimeSpan At, double Value)> Series(int count, Func<int, double> value) =>
        [.. Enumerable.Range(0, count).Select(minute => (_interval * minute, value(minute)))];
}
