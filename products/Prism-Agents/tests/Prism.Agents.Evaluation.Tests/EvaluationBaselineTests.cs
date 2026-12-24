using Prism.Agents.Runs;
using Prism.Agents.Testing;
using static Prism.Agents.Testing.ScriptedSteps;

namespace Prism.Agents.Evaluation.Tests;

/// <summary>WP-8.7, <c>EvaluationBaselineTests</c> (design 13, section 7; EVL-4): no change passes; a regression beyond the tolerance fails and names
/// the cases; an improvement passes and can update the baseline. The baseline is taken from a real evaluation, then compared with reports of the
/// same agent answering better or worse.</summary>
[Trait("Category", "Component")]
public sealed class EvaluationBaselineTests
{
    private static readonly EvaluationCase[] Cases =
    [
        new() { Id = "greeting", Input = "Hello.", Expect = new() { OutputContains = ["hello"] } },
        new() { Id = "find", Input = "Where is order 42?", Expect = new() { ToolsCalled = ["find_order"], OutputContains = ["Monday"] } },
        new() { Id = "polite", Input = "Thanks.", Expect = new() { OutputMatches = "(?i)welcome" } },
    ];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task No_change_passes()
    {
        var baseline = EvaluationBaseline.FromReport(await EvaluateAsync(Good()));

        var comparison = baseline.Compare(await EvaluateAsync(Good()));

        comparison.Passed.Should().BeTrue();
        comparison.Regressions.Should().BeEmpty();
        comparison.Improvements.Should().BeEmpty();
        comparison.Missing.Should().BeEmpty();
        comparison.Added.Should().BeEmpty();
        comparison.Describe().Should().Equal("Score 1.0000 against the baseline's 1.0000 (tolerance 0): no regression.");
    }

    [Fact]
    public async Task A_regression_beyond_the_tolerance_fails_and_names_the_cases()
    {
        var baseline = EvaluationBaseline.FromReport(await EvaluateAsync(Good()));
        var worse = await EvaluateAsync(Worse());

        var comparison = baseline.Compare(worse, tolerance: 0.1);
        var lenient = baseline.Compare(worse, tolerance: 0.4);

        comparison.Passed.Should().BeFalse();
        comparison.Regressed.Should().BeTrue();
        comparison.Regressions.Select(r => (r.Case, r.Before, r.After)).Should().Equal(("find", 1d, 0.3333), ("polite", 1d, 0.5));
        comparison.Regressions[0].Metrics.Should().Equal("Tools called", "Output contains");
        comparison.Describe().Should().Equal(
            "Score 0.6111 against the baseline's 1.0000 (tolerance 0.1): a regression.",
            "  worse: find 1.0000 -> 0.3333; now failing: Tools called, Output contains",
            "  worse: polite 1.0000 -> 0.5000; now failing: Output matches");
        lenient.Passed.Should().BeTrue("a fall of 0.3889 is within a tolerance of 0.4");
        lenient.Regressions.Should().HaveCount(2, "the cases that got worse are named even within the tolerance");
        var slightly = await EvaluateAsync(SlightlyWorse());
        baseline.Compare(slightly, tolerance: 0.2).Passed.Should().BeTrue("a fall of a sixth is within a tolerance of 0.2");
        baseline.Compare(slightly).Passed.Should().BeFalse("with no tolerance, as from cassettes, any fall is a regression");
    }

    [Fact]
    public async Task An_improvement_passes_and_can_update_the_baseline()
    {
        var baseline = EvaluationBaseline.FromReport(await EvaluateAsync(Worse()));
        var path = Path.Combine(Path.GetTempPath(), $"prism-agents-baseline-{Guid.NewGuid():N}", "baseline.json");
        try
        {
            await baseline.SaveAsync(path, Ct);
            var committed = await EvaluationBaseline.LoadAsync(path, Ct);

            var comparison = committed.Compare(await EvaluateAsync(Good()));

            comparison.Passed.Should().BeTrue();
            comparison.Improvements.Select(i => (i.Case, i.Before, i.After)).Should().Equal(("find", 0.3333, 1d), ("polite", 0.5, 1d));
            comparison.Improvements[0].Metrics.Should().Equal("Tools called", "Output contains");
            var updated = comparison.UpdatedBaseline();
            await updated.SaveAsync(path, Ct);
            var reread = await EvaluationBaseline.LoadAsync(path, Ct);
            reread.Score.Should().Be(1);
            reread.ToJson().Should().Be(updated.ToJson());
            reread.Compare(await EvaluateAsync(Worse())).Passed.Should().BeFalse("the updated baseline holds the improvement");
        }
        finally
        {
            Directory.Delete(Path.GetDirectoryName(path)!, recursive: true);
        }
    }

    [Fact]
    public async Task A_case_the_report_lacks_fails_the_comparison_and_a_new_case_does_not()
    {
        var baseline = EvaluationBaseline.FromReport(await EvaluateAsync(Good()));
        var fewer = await EvaluateAsync(Good()[..^1], Cases[..2]);
        var more = await EvaluateAsync([.. Good(), Answer("Hello again.")], [.. Cases, new() { Id = "again", Input = "Hello again." }]);

        var missing = baseline.Compare(fewer);
        var added = baseline.Compare(more);

        (missing.Passed, missing.Regressed).Should().Be((false, false));
        missing.Missing.Should().Equal("polite");
        missing.Describe()[^1].Should().Contain("missing: polite");
        added.Passed.Should().BeTrue();
        added.Added.Should().Equal("again");
    }

    [Fact]
    public void A_baseline_file_of_another_format_or_shape_is_refused()
    {
        var future = () => EvaluationBaseline.FromJson("""{"format": 2, "set": "s", "agent": "a", "score": 1, "cases": []}""");
        var broken = () => EvaluationBaseline.FromJson("""{"format": 1, "set": "s"}""");
        var notJson = () => EvaluationBaseline.FromJson("not json");

        future.Should().Throw<InvalidDataException>().WithMessage("*format is 2*");
        broken.Should().Throw<InvalidDataException>().WithMessage("The baseline is not valid*");
        notJson.Should().Throw<InvalidDataException>();
        var tolerance = () => new EvaluationBaseline("s", "a", 1, []).Compare(new EvaluationReport("s", "a", "e", DateTimeOffset.UnixEpoch, []), 2);
        tolerance.Should().Throw<ArgumentOutOfRangeException>();
    }

    private static Prism.Gateway.Testing.ScriptedResponse[] Good() =>
        [Answer("Hello, how can I help?"), ToolCall("find_order", new { number = "42" }), Answer("It shipped on Monday."), Answer("You are welcome.")];

    private static Prism.Gateway.Testing.ScriptedResponse[] Worse() =>
        [Answer("Hello, how can I help?"), Answer("I do not know."), Answer("Bye.")];

    private static Prism.Gateway.Testing.ScriptedResponse[] SlightlyWorse() =>
        [Answer("Hello, how can I help?"), ToolCall("find_order", new { number = "42" }), Answer("It shipped on Monday."), Answer("Bye.")];

    private static async Task<EvaluationReport> EvaluateAsync(Prism.Gateway.Testing.ScriptedResponse[] script, EvaluationCase[]? cases = null)
    {
        await using var host = await Fixtures.HostAsync(Ct, script);
        var report = await EvaluationRunner.For(host, "support").WithCases(new EvaluationSet("baseline", cases ?? Cases)).RunAsync(Ct);
        report.Cases.Should().OnlyContain(c => c.Status == RunStatus.Completed);
        return report;
    }
}
