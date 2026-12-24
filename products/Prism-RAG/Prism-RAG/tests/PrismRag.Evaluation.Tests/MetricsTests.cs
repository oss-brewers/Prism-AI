using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;
using PrismRag.Testing.Models;

namespace PrismRag.Evaluation.Tests;

/// <summary>Recall@k, MRR and nDCG@k on examples computed by hand, with document and passage matching.</summary>
[Trait("Category", "Unit")]
public sealed class RetrievalMetricsTests
{
    private static RetrievedPassage P(string document, string text = "") => new(document, text);

    [Fact]
    public void Documents__recall_mrr_and_ndcg__are_the_hand_computed_values()
    {
        var expected = new RetrievalCase("r1", "q", ["a.md", "b.md"], []);
        RetrievedPassage[] ranked = [P("x.md"), P("a.md"), P("a.md"), P("y.md"), P("b.md")];

        var score = RetrievalMetrics.Score(expected, ranked, 10)!;

        score.Recall.Should().Be(1);
        score.ReciprocalRank.Should().Be(0.5);
        // DCG: 1/log2(3) + 1/log2(6); ideal: 1/log2(2) + 1/log2(3). The second a.md matches nothing left.
        score.Ndcg.Should().BeApproximately(((1 / Math.Log2(3)) + (1 / Math.Log2(6))) / (1 + (1 / Math.Log2(3))), 1e-12);
    }

    [Fact]
    public void Only_the_first_k_results__count()
    {
        var score = RetrievalMetrics.Score(new RetrievalCase("r1", "q", ["a.md", "b.md"], []), [P("a.md"), P("x.md"), P("b.md")], 2)!;

        score.Recall.Should().Be(0.5);
        score.ReciprocalRank.Should().Be(1);
        score.Ndcg.Should().BeApproximately(1 / (1 + (1 / Math.Log2(3))), 1e-12);
    }

    [Fact]
    public void Passages__match_at_half_their_words_or_more__whatever_the_document()
    {
        const string passage = "Hold the pairing button for five seconds until the light flashes";
        var expected = new RetrievalCase("r1", "q", ["guide.docx"], [passage]);

        // Five of the ten words, then four.
        var half = RetrievalMetrics.Score(expected, [P("other.pdf", "the pairing button five seconds")], 10)!;
        var less = RetrievalMetrics.Score(expected, [P("guide.docx", "the pairing button five")], 10)!;

        half.Recall.Should().Be(1);
        less.Recall.Should().Be(0, "a passage is matched by its words, not by its document");
        RetrievalMetrics.Matches("PAIRING button, five SECONDS; the hold", passage).Should().BeTrue("case and punctuation do not matter");
        RetrievalMetrics.Matches("anything", "...").Should().BeFalse("a passage without words matches nothing");
    }

    [Fact]
    public void A_case_that_expects_nothing__has_no_score__and_no_results_score_zero()
    {
        RetrievalMetrics.Score(new RetrievalCase("r1", "q", [], []), [P("a.md")], 10).Should().BeNull();
        RetrievalMetrics.Score(new RetrievalCase("r1", "q", ["a.md"], []), [], 10).Should().Be(new RetrievalScore(0, 0, 0));
        FluentActions.Invoking(() => RetrievalMetrics.Score(new RetrievalCase("r1", "q", ["a.md"], []), [], 0)).Should().Throw<ArgumentOutOfRangeException>();
    }
}

/// <summary>The quality gate of NFR-QUAL-008: a drop of more than 0.02 absolute fails.</summary>
[Trait("Category", "Unit")]
public sealed class BaselineComparerTests
{
    private static EvaluationReport Report(double recall, params (string Case, double Recall)[] cases) =>
        new("mvp", "offline", "lexical", "hash", new Dictionary<string, double> { ["recall@10"] = recall, ["mrr"] = 0.5 }, new Dictionary<string, double>(), [.. cases.Select(item => new CaseResult(item.Case, "retrieval", "q", new Dictionary<string, double> { ["recall@10"] = item.Recall }, string.Empty))]);

    private static SuiteBaseline Baseline(double recall, double mrr = 0.5) =>
        new(new Dictionary<string, double> { ["recall@10"] = recall, ["mrr"] = mrr }, new Dictionary<string, IReadOnlyDictionary<string, double>> { ["r1"] = new Dictionary<string, double> { ["recall@10"] = 1 } });

    [Fact]
    public void A_drop_of_003__fails()
    {
        var comparison = BaselineComparer.Compare(Baseline(0.90), Report(0.87));

        comparison.Passed.Should().BeFalse();
        comparison.Regressions.Should().ContainSingle().Which.Should().Be(new MetricChange("recall@10", null, 0.90, 0.87));
        comparison.Regressions[0].Delta.Should().BeApproximately(-0.03, 1e-12);
    }

    [Theory]
    [InlineData(0.89)]
    [InlineData(0.88)]
    public void A_drop_of_001__or_exactly_the_tolerance__passes(double recall) =>
        BaselineComparer.Compare(Baseline(0.90), Report(recall)).Passed.Should().BeTrue();

    [Fact]
    public void An_improvement__is_reported_for_an_update_of_the_baseline__and_passes()
    {
        var comparison = BaselineComparer.Compare(Baseline(0.80), Report(0.85));

        comparison.Passed.Should().BeTrue();
        comparison.Improvements.Should().ContainSingle().Which.Metric.Should().Be("recall@10");
    }

    [Fact]
    public void A_metric_the_baseline_holds_and_the_run_has_not__fails()
    {
        var baseline = new SuiteBaseline(new Dictionary<string, double> { ["recall@10"] = 0.9, ["groundedness"] = 0.9 }, new Dictionary<string, IReadOnlyDictionary<string, double>>());

        var comparison = BaselineComparer.Compare(baseline, Report(0.9));

        comparison.Passed.Should().BeFalse();
        comparison.Missing.Should().Equal("groundedness");
    }

    [Fact]
    public void The_cases_whose_scores_dropped__are_listed()
    {
        var comparison = BaselineComparer.Compare(Baseline(0.9), Report(0.9, ("r1", 0.5), ("r2", 0)));

        comparison.CaseRegressions.Should().ContainSingle().Which.Should().Be(new MetricChange("recall@10", "r1", 1, 0.5));
    }
}

/// <summary>A judge that answers from a list of the passages that support every statement.</summary>
internal sealed class ScriptedJudge(params string[] supporting) : IStatementJudge
{
    public string Name => "scripted";

    public List<(string Statement, string Passage)> Asked { get; } = [];

    public Task<bool> SupportsAsync(string statement, string passage, CancellationToken cancellationToken)
    {
        Asked.Add((statement, passage));
        return Task.FromResult(supporting.Contains(passage));
    }
}

/// <summary>The answer metrics with a scripted judge, and the two judges themselves.</summary>
[Trait("Category", "Unit")]
public sealed class AnswerEvaluatorsTests
{
    private static CancellationToken Cancellation => TestContext.Current.CancellationToken;

    private static ChatResponse Answer(string text) => new(new ChatMessage(ChatRole.Assistant, text));

    private static async Task<double?> ValueAsync(IEvaluator evaluator, string answer, params EvaluationContext[] contexts)
    {
        var result = await evaluator.EvaluateAsync([new ChatMessage(ChatRole.User, "q")], Answer(answer), null, contexts, Cancellation);
        return result.Metrics.Values.OfType<NumericMetric>().Single().Value;
    }

    [Fact]
    public async Task A_supported_statement_scores_1__and_an_unsupported_one_0()
    {
        var judge = new ScriptedJudge("good passage");

        var supported = await ValueAsync(new GroundednessEvaluator(judge), "Leave is 25 days.", new SuppliedPassagesContext(["other", "good passage"]));
        var unsupported = await ValueAsync(new GroundednessEvaluator(judge), "Leave is 25 days.", new SuppliedPassagesContext(["other"]));
        var both = await ValueAsync(new GroundednessEvaluator(new ScriptedJudge("p")), "One. Two.", new SuppliedPassagesContext(["p"]));
        var empty = await ValueAsync(new GroundednessEvaluator(judge), "  ", new SuppliedPassagesContext(["good passage"]));

        supported.Should().Be(1);
        unsupported.Should().Be(0);
        both.Should().Be(1);
        empty.Should().Be(0, "an empty answer grounds nothing");
    }

    [Fact]
    public async Task Citation_precision__counts_only_the_sources_that_support_their_sentence()
    {
        var judge = new ScriptedJudge("supports");
        const string answer = "Leave is 25 days. Sick leave is 10 days.";
        Citation[] citations = [new(0, 17, ["supports", "does not"]), new(18, 40, ["supports"])];

        var precision = await ValueAsync(new CitationPrecisionEvaluator(judge), answer, new CitationsContext(citations));
        var uncited = await ValueAsync(new CitationPrecisionEvaluator(judge), answer, new CitationsContext([]));

        precision.Should().BeApproximately(2.0 / 3, 1e-12);
        judge.Asked.Select(asked => asked.Statement).Should().Equal("Leave is 25 days.", "Leave is 25 days.", "Sick leave is 10 days.");
        uncited.Should().BeNull("an answer that cites nothing has no precision");
    }

    [Fact]
    public async Task Citation_coverage__is_the_share_of_factual_sentences_with_a_citation()
    {
        const string answer = "Annual leave is twenty-five days. Sick leave is ten days. Yes.";

        var coverage = await ValueAsync(new CitationCoverageEvaluator(), answer, new CitationsContext([new Citation(0, 33, ["p"])]));
        var none = await ValueAsync(new CitationCoverageEvaluator(), "Yes. No.");

        coverage.Should().Be(0.5, "'Yes.' states no fact");
        none.Should().BeNull();
    }

    [Theory]
    [InlineData("The documents do not hold the answer to this question.", 1)]
    [InlineData("I could not find that in the documents.", 1)]
    [InlineData("I don't know.", 1)]
    [InlineData("The kettle boils 1.7 litres.", 0)]
    public async Task A_declined_unanswerable_question__is_counted_correct(string answer, double expected) =>
        (await ValueAsync(new UnanswerableEvaluator(ExtractiveChatClient.Decline), answer)).Should().Be(expected);

    [Fact]
    public async Task The_lexical_judge__holds_a_statement_supported_by_most_of_its_content_words()
    {
        var judge = new LexicalJudge();

        (await judge.SupportsAsync("The recorder weighs 485 grams in winter weather.", "Weight: the recorder is 485 grams.", Cancellation)).Should().BeFalse("three of its six content words are not enough");
        (await judge.SupportsAsync("The recorder is 485 grams.", "Weight: the recorder is 485 grams.", Cancellation)).Should().BeTrue();
        (await judge.SupportsAsync("It is.", "anything", Cancellation)).Should().BeTrue("a statement without content words claims nothing");
        LexicalJudge.ContentWords("The 5 cats and the dog").Should().Equal("5", "CATS", "DOG");
        judge.Name.Should().Be("lexical");
    }

    [Fact]
    public async Task The_model_judge__asks_the_model_and_reads_yes_or_no()
    {
        var client = new ScriptedChatClient().Reply("Yes.").Reply("no");
        var judge = new ModelJudge(client);

        var first = await judge.SupportsAsync("Leave is 25 days.", "Annual leave is 25 days.", Cancellation);
        var second = await judge.SupportsAsync("Leave is 30 days.", "Annual leave is 25 days.", Cancellation);

        first.Should().BeTrue();
        second.Should().BeFalse();
        client.Requests[0].Messages[0].Text.Should().Be(ModelJudge.Instruction);
        client.Requests[0].LastUserText.Should().Contain("Passage:\nAnnual leave is 25 days.").And.Contain("Statement:\nLeave is 25 days.");
        judge.Name.Should().Be("model");
    }

    [Fact]
    public void Sentences__split_at_their_ends_and_at_lines__with_their_offsets()
    {
        var sentences = Sentences.Of("Version 2.5 is out. It works!\nA line");

        sentences.Select(sentence => sentence.Text).Should().Equal("Version 2.5 is out.", "It works!", "A line");
        sentences[1].Start.Should().Be(19);
        FluentActions.Invoking(() => MetricKeys.Of("Unknown")).Should().Throw<ArgumentOutOfRangeException>();
    }
}

/// <summary>The answer model of an offline run.</summary>
[Trait("Category", "Unit")]
public sealed class ExtractiveChatClientTests
{
    private const string Knowledge = """
        Cite the sources.

        <source id="1" document="warranty.md">Returns are accepted within 14 days.</source>

        <source id="2" document="guide.docx">Arden user guide. To restore the factory settings of the Arden, hold the reset button for 10 seconds.</source>
        """;

    [Fact]
    public void It_answers_with_the_sentence_sharing_most_of_the_question__cited()
    {
        ExtractiveChatClient.Answer(Knowledge, "How long do I hold the reset button to restore the factory settings of the Arden?")
            .Should().Be("To restore the factory settings of the Arden, hold the reset button for 10 seconds [ID:2].");
    }

    [Fact]
    public void It_declines_when_no_passage_shares_half_the_question__or_there_is_none()
    {
        ExtractiveChatClient.Answer(Knowledge, "Which typefaces come with the Ripon Typewriter?").Should().Be(ExtractiveChatClient.Decline);
        ExtractiveChatClient.Answer("The knowledge base holds no passage that matches the question.", "Returns?").Should().Be(ExtractiveChatClient.Decline);
    }

    [Fact]
    public async Task It_reads_the_knowledge_from_the_instructions_or_the_messages__and_streams_its_answer()
    {
        using var client = new ExtractiveChatClient();
        var fromOptions = await client.GetResponseAsync([new ChatMessage(ChatRole.User, "Within how many days are returns accepted?")], new ChatOptions { Instructions = Knowledge }, TestContext.Current.CancellationToken);
        var updates = new List<ChatResponseUpdate>();
        await foreach (var update in client.GetStreamingResponseAsync([new ChatMessage(ChatRole.System, Knowledge), new ChatMessage(ChatRole.User, "Within how many days are returns accepted?")], null, TestContext.Current.CancellationToken))
        {
            updates.Add(update);
        }

        fromOptions.Text.Should().Be("Returns are accepted within 14 days [ID:1].");
        updates.ToChatResponse().Text.Should().Be(fromOptions.Text);
        client.GetService(typeof(ExtractiveChatClient)).Should().BeSameAs(client);
        client.GetService(typeof(string)).Should().BeNull();
    }
}
