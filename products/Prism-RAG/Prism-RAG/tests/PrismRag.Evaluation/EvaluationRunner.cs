using System.Globalization;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace PrismRag.Evaluation;

/// <summary>What a run did: its report, and whether it ingested the corpus or reused one ingested before.</summary>
/// <param name="Report">The report.</param>
/// <param name="Ingested">Whether the corpus was ingested by this run.</param>
public sealed record EvaluationRun(EvaluationReport Report, bool Ingested);

/// <summary>
/// Runs a suite (WP-4.11): prepares the corpus on the target, scores every retrieval case with recall@k, MRR and nDCG@k,
/// every answer case with groundedness, citation precision and citation coverage, and every unanswerable case with
/// unanswerable handling, each judged by the judge given, and gathers the scores into a report.
/// </summary>
/// <param name="target">What the suite runs against.</param>
/// <param name="judge">The judge of statements.</param>
/// <param name="mode">How the models were reached, for the report.</param>
/// <param name="strategy">The retrieval strategy the run evaluates, named in its report (C5.9).</param>
public sealed class EvaluationRunner(IEvaluationTarget target, IStatementJudge judge, string mode, string strategy = "hybrid")
{
    public async Task<EvaluationRun> RunAsync(EvaluationSuite suite, Corpus corpus, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(suite);
        ArgumentNullException.ThrowIfNull(corpus);
        var ingested = await target.PrepareAsync(corpus, cancellationToken).ConfigureAwait(false);
        var results = new List<CaseResult>();
        foreach (var item in corpus.Retrieval)
        {
            results.Add(await RetrievalAsync(item, suite.K, cancellationToken).ConfigureAwait(false));
        }

        IEvaluator[] answers = [new GroundednessEvaluator(judge), new CitationPrecisionEvaluator(judge), new CitationCoverageEvaluator()];
        long tokens = 0;
        var answered = 0;
        foreach (var item in corpus.Answers)
        {
            var answer = await target.AnswerAsync(item.Question, cancellationToken).ConfigureAwait(false);
            tokens += answer.Tokens;
            answered++;
            var metrics = await EvaluateAsync(answers, item.Question, answer, cancellationToken).ConfigureAwait(false);
            results.Add(new CaseResult(item.Id, "answer", item.Question, metrics, answer.Text));
        }

        IEvaluator[] declines = [new UnanswerableEvaluator(target.EmptyResponse)];
        foreach (var item in corpus.Unanswerable)
        {
            var answer = await target.AnswerAsync(item.Question, cancellationToken).ConfigureAwait(false);
            tokens += answer.Tokens;
            answered++;
            var metrics = await EvaluateAsync(declines, item.Question, answer, cancellationToken).ConfigureAwait(false);
            results.Add(new CaseResult(item.Id, "unanswerable", item.Question, metrics, answer.Text));
        }

        var cost = new Dictionary<string, double>(StringComparer.Ordinal)
        {
            ["cost.answers"] = answered,
            ["cost.answer_tokens"] = tokens,
            ["cost.answer_tokens_mean"] = answered == 0 ? 0 : Math.Round((double)tokens / answered, 1),
        };
        return new EvaluationRun(EvaluationReport.Of(suite.Name, mode, judge.Name, corpus.Hash(), suite.K, results) with { Strategy = strategy, Cost = cost }, ingested);
    }

    private async Task<CaseResult> RetrievalAsync(RetrievalCase item, int k, CancellationToken cancellationToken)
    {
        var ranked = await target.RetrieveAsync(item.Question, k, cancellationToken).ConfigureAwait(false);
        var score = RetrievalMetrics.Score(item, ranked, k);
        var metrics = score is null
            ? new Dictionary<string, double>(StringComparer.Ordinal)
            : new Dictionary<string, double>(StringComparer.Ordinal) { [MetricKeys.Recall(k)] = score.Recall, [MetricKeys.Mrr] = score.ReciprocalRank, [MetricKeys.Ndcg(k)] = score.Ndcg };
        var detail = string.Join("; ", ranked.Take(3).Select((passage, index) => string.Create(CultureInfo.InvariantCulture, $"{index + 1}. {passage.Document}")));
        return new CaseResult(item.Id, "retrieval", item.Question, metrics, detail);
    }

    // Each evaluator's metrics that have a value, by metric key; a metric without one does not apply to the answer.
    private static async Task<Dictionary<string, double>> EvaluateAsync(IEnumerable<IEvaluator> evaluators, string question, EvaluatedAnswer answer, CancellationToken cancellationToken)
    {
        EvaluationContext[] contexts = [new SuppliedPassagesContext(answer.Supplied), new CitationsContext(answer.Citations)];
        var response = new ChatResponse(new ChatMessage(ChatRole.Assistant, answer.Text));
        var metrics = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (var evaluator in evaluators)
        {
            var result = await evaluator.EvaluateAsync([new ChatMessage(ChatRole.User, question)], response, null, contexts, cancellationToken).ConfigureAwait(false);
            foreach (var metric in result.Metrics.Values.OfType<NumericMetric>().Where(metric => metric.Value is not null))
            {
                metrics[MetricKeys.Of(metric.Name)] = metric.Value!.Value;
            }
        }

        return metrics;
    }
}
