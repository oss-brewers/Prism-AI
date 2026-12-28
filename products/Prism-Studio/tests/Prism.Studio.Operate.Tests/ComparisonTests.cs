using Prism.Studio.Operate.Evaluation;

namespace Prism.Studio.Operate.Tests;

/// <summary>T11.5: two runs of one set compared case by case: a case that passed and now fails is shown first, then those that now pass, then those
/// only one run has, then the unchanged; each with its outcome, cost and duration in both.</summary>
[Trait("Category", "Unit")]
public sealed class ComparisonTests
{
    private static CaseResult Result(string key, string outcome, decimal? cost = null, int? ms = null) =>
        new(Guid.CreateVersion7(), key, $"Input of {key}", outcome, outcome == CaseOutcomes.Failed ? [new EvaluationCheck("Output contains", EvaluationCheck.Rule, false, $"{key} missed it.")] : [])
        {
            Cost = cost,
            DurationMs = ms,
        };

    [Fact]
    public void A_case_that_passed_and_now_fails_is_shown_first()
    {
        var from = new[] { Result("a", CaseOutcomes.Passed), Result("b", CaseOutcomes.Passed, 0.01m, 900), Result("c", CaseOutcomes.Failed), Result("d", CaseOutcomes.Passed), Result("gone", CaseOutcomes.Passed) };
        var to = new[] { Result("a", CaseOutcomes.Passed), Result("b", CaseOutcomes.Failed, 0.03m, 1400), Result("c", CaseOutcomes.Passed), Result("d", CaseOutcomes.NotGraded), Result("new", CaseOutcomes.Passed) };

        var compared = EvaluationComparison.Compare(from, to, ["a", "b", "c", "d", "new", "gone"]);

        compared.Select(c => (c.Key, c.Change)).Should().Equal(("b", "regressed"), ("d", "regressed"), ("c", "fixed"), ("new", "added"), ("gone", "removed"), ("a", "unchanged"));
        var b = compared[0];
        (b.From, b.To, b.FromOutcome, b.ToOutcome).Should().Be((true, false, CaseOutcomes.Passed, CaseOutcomes.Failed));
        (b.FromCost, b.ToCost, b.FromDurationMs, b.ToDurationMs).Should().Be((0.01m, 0.03m, 900, 1400));
        b.Note.Should().Be("b missed it.");
        compared.Single(c => c.Key == "d").ToOutcome.Should().Be(CaseOutcomes.NotGraded, "a case not graded did not pass");
        compared.Single(c => c.Key == "new").From.Should().BeNull();
        compared.Single(c => c.Key == "gone").To.Should().BeNull();
    }

    [Fact]
    public void Within_a_kind_of_change_the_sets_order_holds()
    {
        var from = new[] { Result("z", CaseOutcomes.Passed), Result("y", CaseOutcomes.Passed), Result("x", CaseOutcomes.Passed) };
        var to = new[] { Result("x", CaseOutcomes.Failed), Result("y", CaseOutcomes.Error), Result("z", CaseOutcomes.Failed) };

        EvaluationComparison.Compare(from, to, ["y", "z", "x"]).Select(c => c.Key).Should().Equal("y", "z", "x");
    }
}
