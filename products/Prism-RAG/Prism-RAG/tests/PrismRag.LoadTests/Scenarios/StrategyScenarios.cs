using System.Globalization;
using System.Text;
using PrismRag.LoadTests.Harness;
using PrismRag.Templates.Contracts;

namespace PrismRag.LoadTests.Scenarios;

/// <summary>
/// RAG-PERF-7 under load (C7.4): <c>corrective</c> with one round against <c>hybrid</c>, with the simulated model behind
/// Prism Gateway as the grader and the rewriter. The simulated model grades every passage irrelevant, so each retrieval
/// that may correct does: it grades, rewrites the query, retrieves again and grades the new passages. Each of the profile's
/// users asks the same question three ways in turn: <c>hybrid</c>; <c>corrective</c> with no round (it grades once and
/// stops); and <c>corrective</c> with one round. Each question carries a mark of its own, so that neither the grade cache
/// nor the query embedding cache answers for it. The round's cost is the third's 95th percentile less the second's, held to
/// the latency of two model calls (the simulated model's first token, after which a JSON answer comes whole) and one
/// hybrid retrieval, as L08 section 11 reads the requirement; each form's cost over <c>hybrid</c> is noted, which the
/// requirement asks to be published.
/// </summary>
[Trait("Category", "Perf")]
[Collection(LoadCollection.Name)]
public sealed class CorrectiveLoadScenario(LoadEnvironment environment)
{
    private const string Hybrid = "corrective.hybrid";
    private const string Graded = "corrective.graded";
    private const string Round = "corrective.round";

    [Fact]
    public async Task One_correction_round_under_load__adds_at_most_two_model_calls_and_a_retrieval()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var reference = await environment.ReferenceAsync(cancellation);
        var questions = ReferenceCorpus.Questions(environment.Profile.Corpus, 1_000).ToList();
        var recorder = environment.Session.Recorder;
        var model = environment.Deployment.Model;

        // Alone, one retrieval with a round asks the model: a grading of what the first retrieval finds above the threshold,
        // when it finds a passage, a rewrite, and a grading of what the rewritten query finds that was not graded already.
        // The simulated model's grades make the strategy correct, so at least the rewrite is asked for, or the measure below
        // would be of nothing.
        var before = model.Completions;
        var probe = await reference.Workspace.RetrieveAsync(reference.Dataset, Marked(questions[0].Text, "probe"), cancellation, "corrective", new { rounds = 1 });
        probe.Kind.Should().Be(OutcomeKind.Ok, "a corrective retrieval answers");
        (model.Completions - before).Should().BeGreaterThanOrEqualTo(1, "the round rewrites the query, after grading whatever the first retrieval found");

        await environment.RunAsync(
            environment.Profile.Users,
            async (operation, user, iteration, token) =>
            {
                var question = questions[(int)(((user * 7_919L) + iteration) % questions.Count)].Text;
                var mark = Guid.CreateVersion7().ToString("N");
                await recorder.MeasureAsync(operation ?? Hybrid, next => reference.Workspace.RetrieveAsync(reference.Dataset, Marked(question, mark + "h"), next), token);
                await recorder.MeasureAsync(operation ?? Graded, next => reference.Workspace.RetrieveAsync(reference.Dataset, Marked(question, mark + "g"), next, "corrective", new { rounds = 0 }), token);
                await recorder.MeasureAsync(operation ?? Round, next => reference.Workspace.RetrieveAsync(reference.Dataset, Marked(question, mark + "r"), next, "corrective", new { rounds = 1 }), token);
            },
            cancellation);

        var hybrid = recorder.Stats(Hybrid);
        var graded = recorder.Stats(Graded);
        var round = recorder.Stats(Round);
        var modelCall = environment.Profile.ModelFirstToken.TotalMilliseconds;
        var hybridP95 = P95(hybrid);
        var allowance = (2 * modelCall) + hybridP95;
        var report = new LoadReport("corrective", environment.Profile);
        report.Gate(Gates.CorrectiveRoundAgainstAllowance, (P95(round) - P95(graded)) / allowance);
        report.Note(Hybrid, hybrid);
        report.Note(Graded, graded);
        report.Note(Round, round);
        report.Note("model.callMs", modelCall);
        report.Note("allowance.ms", Math.Round(allowance, 1));
        report.Note("round.addedP95Ms", Math.Round(P95(round) - P95(graded), 1));
        report.Note("graded.addedToHybridP95Ms", Math.Round(P95(graded) - hybridP95, 1));
        report.Note("round.addedToHybridP95Ms", Math.Round(P95(round) - hybridP95, 1));
        report.Note("users", environment.Profile.Users);
        await environment.FinishAsync(report, cancellation);
        new[] { hybrid, graded, round }.Should().AllSatisfy(stats => stats.ErrorRate.Should().Be(0, string.Join("; ", stats.Errors.Keys)));
    }

    private static string Marked(string question, string mark) => string.Create(CultureInfo.InvariantCulture, $"{question} [run:{mark}]");

    private static double P95(OperationStats stats) => ChatLoadScenario.Percentile(stats.Latency, 95);
}

/// <summary>
/// A template test under load (C7.4): the profile's users test the corpus's ingestion template on a document's text with
/// <c>POST /rag/v1/templates:test</c>, which runs the template's stages, the embedding through Prism Gateway included, and
/// stores nothing. A tenant runs at most <see cref="TemplateTestLimits.PerMinute"/> tests a minute, so most requests are
/// refused with 429; a refused user waits a second, as a client backing off would. No requirement sets a target: the
/// admitted tests' latency and the refusals are reported, and a test that fails, or any answer but a success or a 429,
/// fails the scenario.
/// </summary>
[Trait("Category", "Perf")]
[Collection(LoadCollection.Name)]
public sealed class TemplateTestLoadScenario(LoadEnvironment environment)
{
    private const string Operation = "template.test";

    [Fact]
    public async Task Template_tests_under_load__succeed_or_are_refused_with_429__and_never_fail()
    {
        var cancellation = TestContext.Current.CancellationToken;
        var reference = await environment.ReferenceAsync(cancellation);
        var recorder = environment.Session.Recorder;
        var samples = Enumerable.Range(1, 20).Select(number => Encoding.UTF8.GetString(ReferenceCorpus.Markdown(number, sections: 3, seed: 74).Content)).ToList();

        var measured = await environment.RunAsync(
            environment.Profile.Users,
            async (operation, user, iteration, token) =>
            {
                // No test in the warm-up: it would take the minute's permits, and the measured phase would see refusals only.
                if (operation is not null)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), LoadEnvironment.Time, token);
                    return;
                }

                var sample = samples[(int)((user + iteration) % samples.Count)];
                var outcome = await recorder.MeasureAsync(Operation, next => reference.Workspace.TestTemplateAsync(reference.Template, sample, next), token);
                if (outcome?.Kind == OutcomeKind.Throttled)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), LoadEnvironment.Time, token);
                }
            },
            cancellation);

        var stats = recorder.Stats(Operation);
        var report = new LoadReport("template-test", environment.Profile);
        report.Note(Operation, stats);
        report.Note("admitted.p50Ms", Math.Round(ChatLoadScenario.Percentile(stats.Latency, 50), 1));
        report.Note("admitted.p95Ms", Math.Round(ChatLoadScenario.Percentile(stats.Latency, 95), 1));
        report.Note("admitted.perMinute", Math.Round(stats.Succeeded / measured.TotalMinutes, 1));
        report.Note("limit.perMinute", TemplateTestLimits.PerMinute);
        report.Note("refused", stats.Throttled);
        report.Note("refused.withRetryAfter", stats.ThrottledWithRetryAfter);
        report.Note("users", environment.Profile.Users);
        await environment.FinishAsync(report, cancellation);
        stats.Succeeded.Should().BeGreaterThan(0, "the tenant's tests within the limit run");
        stats.ErrorRate.Should().Be(0, "a test succeeds or is refused with 429: {0}", string.Join("; ", stats.Errors.Keys));
    }
}
