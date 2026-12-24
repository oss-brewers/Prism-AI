using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;

namespace PrismRag.Evaluation;

/// <summary>The keys of the metrics in reports and baselines, and the targets of product 03 §6 for each.</summary>
public static class MetricKeys
{
    public const string Mrr = "mrr";
    public const string Groundedness = "groundedness";
    public const string CitationPrecision = "citation-precision";
    public const string CitationCoverage = "citation-coverage";
    public const string Unanswerable = "unanswerable";

    public static string Recall(int k) => $"recall@{k.ToString(CultureInfo.InvariantCulture)}";

    public static string Ndcg(int k) => $"ndcg@{k.ToString(CultureInfo.InvariantCulture)}";

    /// <summary>The targets of NFR-QUAL-001…006 by metric key, for a suite of k results.</summary>
    public static IReadOnlyDictionary<string, double> Targets(int k) => new Dictionary<string, double>(StringComparer.Ordinal)
    {
        [Recall(k)] = 0.85,
        [Ndcg(k)] = 0.70,
        [Groundedness] = 0.85,
        [CitationPrecision] = 0.90,
        [CitationCoverage] = 0.80,
        [Unanswerable] = 0.90,
    };

    /// <summary>The key of an answer metric by its evaluator's name.</summary>
    public static string Of(string evaluatorMetric) => evaluatorMetric switch
    {
        AnswerMetrics.Groundedness => Groundedness,
        AnswerMetrics.CitationPrecision => CitationPrecision,
        AnswerMetrics.CitationCoverage => CitationCoverage,
        AnswerMetrics.Unanswerable => Unanswerable,
        _ => throw new ArgumentOutOfRangeException(nameof(evaluatorMetric), evaluatorMetric, "No such answer metric."),
    };
}

/// <summary>The scores of one case, by metric key; a metric that does not apply to it is absent.</summary>
/// <param name="Id">The case's id.</param>
/// <param name="Kind"><c>retrieval</c>, <c>answer</c> or <c>unanswerable</c>.</param>
/// <param name="Question">The question.</param>
/// <param name="Metrics">The scores.</param>
/// <param name="Detail">What was retrieved or answered, for reading the report.</param>
public sealed record CaseResult(string Id, string Kind, string Question, IReadOnlyDictionary<string, double> Metrics, string Detail);

/// <summary>
/// The result of a run (design 10 §7.2): per metric the mean over the cases it applies to, the targets it is held to,
/// and every case's scores. The mode, the judge and the corpus hash say what produced it.
/// </summary>
/// <param name="Suite">The suite's name.</param>
/// <param name="Mode">How the models were reached: <c>offline</c>, <c>record</c> or <c>replay</c>.</param>
/// <param name="Judge">The judge's name.</param>
/// <param name="CorpusHash">The corpus's hash.</param>
/// <param name="Metrics">The means by metric key.</param>
/// <param name="Targets">The target of each metric that has one.</param>
/// <param name="Cases">Every case's scores.</param>
public sealed record EvaluationReport(string Suite, string Mode, string Judge, string CorpusHash, IReadOnlyDictionary<string, double> Metrics, IReadOnlyDictionary<string, double> Targets, IReadOnlyList<CaseResult> Cases)
{
    /// <summary>The report of the cases' scores: each metric the mean of the cases it applies to, rounded to four places.</summary>
    public static EvaluationReport Of(string suite, string mode, string judge, string corpusHash, int k, IReadOnlyList<CaseResult> cases)
    {
        ArgumentNullException.ThrowIfNull(cases);
        var metrics = cases.SelectMany(result => result.Metrics).GroupBy(pair => pair.Key, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => Math.Round(group.Average(pair => pair.Value), 4), StringComparer.Ordinal);
        var targets = MetricKeys.Targets(k).Where(target => metrics.ContainsKey(target.Key)).ToDictionary(StringComparer.Ordinal);
        return new EvaluationReport(suite, mode, judge, corpusHash, metrics, targets, cases);
    }

    /// <summary>The metrics below their targets.</summary>
    public IReadOnlyList<string> BelowTarget => [.. Targets.Where(target => Metrics[target.Key] < target.Value).Select(target => target.Key)];

    /// <summary>Writes <c>{suite}.json</c> and <c>{suite}.html</c> to the folder, and returns their paths.</summary>
    public (string Json, string Html) Write(string folder, BaselineComparison? comparison = null)
    {
        Directory.CreateDirectory(folder);
        var json = Path.Combine(folder, $"{Suite}.json");
        var html = Path.Combine(folder, $"{Suite}.html");
        File.WriteAllText(json, JsonSerializer.Serialize(this, EvaluationSuite.Json));
        File.WriteAllText(html, Html(comparison));
        return (json, html);
    }

    /// <summary>The report as a page: the metrics with their targets and baseline, then every case.</summary>
    public string Html(BaselineComparison? comparison = null)
    {
        static string E(string text) => WebUtility.HtmlEncode(text);
        static string N(double value) => value.ToString("0.0000", CultureInfo.InvariantCulture);
        var page = new StringBuilder();
        page.Append("<!doctype html><html lang=\"en-GB\"><head><meta charset=\"utf-8\"><title>Evaluation: ").Append(E(Suite)).Append("</title>")
            .Append("<style>body{font-family:sans-serif;margin:2rem}table{border-collapse:collapse}td,th{border:1px solid #999;padding:.25rem .5rem;text-align:left}.fail{color:#a00}</style></head><body>")
            .Append("<h1>Evaluation: ").Append(E(Suite)).Append("</h1>")
            .Append("<p>Mode ").Append(E(Mode)).Append(", judge ").Append(E(Judge)).Append(", corpus ").Append(E(CorpusHash[..Math.Min(12, CorpusHash.Length)])).Append(".</p>")
            .Append("<table><caption>Metrics</caption><tr><th>Metric</th><th>Value</th><th>Target</th><th>Baseline</th></tr>");
        foreach (var (key, value) in Metrics)
        {
            var target = Targets.TryGetValue(key, out var goal) ? N(goal) : string.Empty;
            var baseline = comparison?.Baseline.TryGetValue(key, out var before) == true ? N(before) : string.Empty;
            var failed = (Targets.TryGetValue(key, out var aim) && value < aim) || comparison?.Regressions.Any(change => change.Metric == key) == true;
            page.Append(failed ? "<tr class=\"fail\">" : "<tr>").Append("<td>").Append(E(key)).Append("</td><td>").Append(N(value)).Append("</td><td>").Append(target).Append("</td><td>").Append(baseline).Append("</td></tr>");
        }

        page.Append("</table><h2>Cases</h2><table><tr><th>Case</th><th>Kind</th><th>Question</th><th>Scores</th><th>Detail</th></tr>");
        foreach (var result in Cases)
        {
            page.Append("<tr><td>").Append(E(result.Id)).Append("</td><td>").Append(E(result.Kind)).Append("</td><td>").Append(E(result.Question)).Append("</td><td>")
                .Append(E(string.Join(", ", result.Metrics.Select(pair => $"{pair.Key} {N(pair.Value)}")))).Append("</td><td>").Append(E(result.Detail)).Append("</td></tr>");
        }

        return page.Append("</table></body></html>").ToString();
    }
}

/// <summary>The committed scores of a suite: the means and every case's scores.</summary>
/// <param name="Metrics">The means by metric key.</param>
/// <param name="Cases">Each case's scores by metric key.</param>
public sealed record SuiteBaseline(IReadOnlyDictionary<string, double> Metrics, IReadOnlyDictionary<string, IReadOnlyDictionary<string, double>> Cases)
{
    /// <summary>The baseline a report would give.</summary>
    public static SuiteBaseline Of(EvaluationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new SuiteBaseline(report.Metrics, report.Cases.ToDictionary(result => result.Id, result => result.Metrics, StringComparer.Ordinal));
    }
}

/// <summary>The committed baselines by suite: <c>tests/eval/baseline.json</c>.</summary>
/// <param name="Suites">The baseline of each suite.</param>
public sealed record BaselineFile(IReadOnlyDictionary<string, SuiteBaseline> Suites)
{
    public static BaselineFile Load(string path) =>
        File.Exists(path)
            ? JsonSerializer.Deserialize<BaselineFile>(File.ReadAllText(path), EvaluationSuite.Json) ?? new BaselineFile(new Dictionary<string, SuiteBaseline>())
            : new BaselineFile(new Dictionary<string, SuiteBaseline>());

    /// <summary>This file with one suite's baseline replaced, as a reviewed improvement updates it.</summary>
    public BaselineFile With(string suite, SuiteBaseline baseline) =>
        new(new Dictionary<string, SuiteBaseline>(Suites, StringComparer.Ordinal) { [suite] = baseline });

    public void Save(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, EvaluationSuite.Json) + "\n");
    }
}

/// <summary>A metric that moved, overall or for one case.</summary>
/// <param name="Metric">The metric key.</param>
/// <param name="Case">The case, or null for the mean.</param>
/// <param name="Before">The baseline's value.</param>
/// <param name="After">The run's value.</param>
public sealed record MetricChange(string Metric, string? Case, double Before, double After)
{
    public double Delta => After - Before;
}

/// <summary>How a run compares with the baseline: it passes when no gated metric dropped by more than the tolerance and none is missing.</summary>
/// <param name="Baseline">The baseline's means.</param>
/// <param name="Regressions">The means that dropped by more than the tolerance.</param>
/// <param name="Improvements">The means that rose, for a reviewed update of the baseline.</param>
/// <param name="Missing">The baseline's metrics the run has not.</param>
/// <param name="CaseRegressions">The cases whose scores dropped by more than the tolerance, to see what a regression is made of.</param>
public sealed record BaselineComparison(IReadOnlyDictionary<string, double> Baseline, IReadOnlyList<MetricChange> Regressions, IReadOnlyList<MetricChange> Improvements, IReadOnlyList<string> Missing, IReadOnlyList<MetricChange> CaseRegressions)
{
    public bool Passed => Regressions.Count == 0 && Missing.Count == 0;
}

/// <summary>Compares a run with the baseline (NFR-QUAL-008): a gated metric that drops by more than 0.02 absolute fails.</summary>
public static class BaselineComparer
{
    /// <summary>The largest drop that passes.</summary>
    public const double Tolerance = 0.02;

    // A drop of exactly the tolerance passes, though floating point may see it a hair larger.
    private const double Epsilon = 1e-9;

    public static BaselineComparison Compare(SuiteBaseline baseline, EvaluationReport report, double tolerance = Tolerance)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(report);
        var regressions = new List<MetricChange>();
        var improvements = new List<MetricChange>();
        var missing = new List<string>();
        foreach (var (metric, before) in baseline.Metrics)
        {
            if (!report.Metrics.TryGetValue(metric, out var after))
            {
                missing.Add(metric);
            }
            else if (before - after > tolerance + Epsilon)
            {
                regressions.Add(new MetricChange(metric, null, before, after));
            }
            else if (after - before > Epsilon)
            {
                improvements.Add(new MetricChange(metric, null, before, after));
            }
        }

        var cases = new List<MetricChange>();
        foreach (var result in report.Cases)
        {
            if (!baseline.Cases.TryGetValue(result.Id, out var scores))
            {
                continue;
            }

            cases.AddRange(result.Metrics.Where(pair => scores.TryGetValue(pair.Key, out var before) && before - pair.Value > tolerance + Epsilon)
                .Select(pair => new MetricChange(pair.Key, result.Id, scores[pair.Key], pair.Value)));
        }

        return new BaselineComparison(baseline.Metrics, regressions, improvements, missing, cases);
    }
}
