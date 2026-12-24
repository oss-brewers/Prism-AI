using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI.Evaluation.Reporting;

namespace Prism.Agents.Evaluation;

/// <summary>The results of an evaluation (design 13, section 7; EVL-3): per case, per metric and in total, with the usage and cost of every run.
/// Written as JSON (<see cref="ToJson"/>) and as Markdown (<see cref="ToMarkdown"/>), both stable for a given set of results, and through the
/// library's reporting store (<see cref="WriteToAsync"/>), so that its own tools can render it.</summary>
public sealed class EvaluationReport
{
    /// <summary>The version of the JSON form.</summary>
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, IndentSize = 2, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Creates a report.</summary>
    /// <param name="set">The set's name.</param>
    /// <param name="agent">The agent evaluated.</param>
    /// <param name="execution">The execution's name, which the library's store groups results by.</param>
    /// <param name="createdAt">When the evaluation began.</param>
    /// <param name="cases">The results of the cases, in the set's order.</param>
    public EvaluationReport(string set, string agent, string execution, DateTimeOffset createdAt, IEnumerable<EvaluationCaseResult> cases)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(set);
        ArgumentException.ThrowIfNullOrWhiteSpace(agent);
        ArgumentException.ThrowIfNullOrWhiteSpace(execution);
        ArgumentNullException.ThrowIfNull(cases);
        Set = set;
        Agent = agent;
        Execution = execution;
        CreatedAt = createdAt;
        Cases = [.. cases];
        Metrics = [.. Cases.SelectMany(c => c.Metrics).GroupBy(m => m.Name, StringComparer.Ordinal)
            .Select(g => new EvaluationMetricSummary(g.Key, g.Count(), g.Count(m => m.Passed)))];
    }

    /// <summary>The set's name.</summary>
    public string Set { get; }

    /// <summary>The agent evaluated.</summary>
    public string Agent { get; }

    /// <summary>The execution's name.</summary>
    public string Execution { get; }

    /// <summary>When the evaluation began.</summary>
    public DateTimeOffset CreatedAt { get; }

    /// <summary>The results of the cases, in the set's order.</summary>
    public IReadOnlyList<EvaluationCaseResult> Cases { get; }

    /// <summary>Each metric over the cases that have it, in the order the metrics first appear.</summary>
    public IReadOnlyList<EvaluationMetricSummary> Metrics { get; }

    /// <summary>The mean of the cases' scores, from 0 to 1; 0 for a set with no case.</summary>
    public double Score => Cases.Count == 0 ? 0 : Cases.Average(c => c.Score);

    /// <summary>The cases whose every metric passed.</summary>
    public int Passed => Cases.Count(c => c.Passed);

    /// <summary>The cases with a metric that failed.</summary>
    public int Failed => Cases.Count - Passed;

    /// <summary>The steps of every run.</summary>
    public int Steps => Cases.Sum(c => c.Steps);

    /// <summary>The input tokens of every run.</summary>
    public long InputTokens => Cases.Sum(c => c.InputTokens);

    /// <summary>The output tokens of every run.</summary>
    public long OutputTokens => Cases.Sum(c => c.OutputTokens);

    /// <summary>The cost of every run; null when a run's cost is unknown, or the runs' currencies differ.</summary>
    public decimal? Cost => Cases.Where(c => c.Run is not null).ToList() is { Count: > 0 } runs && runs.All(c => c.Cost is not null) && runs.Select(c => c.Currency).Distinct().Count() == 1
        ? runs.Sum(c => c.Cost!.Value)
        : null;

    /// <summary>The currency of <see cref="Cost"/>.</summary>
    public string? Currency => Cost is null ? null : Cases.First(c => c.Run is not null).Currency;

    /// <summary>A score rounded as the report and the baseline write it: to four decimals.</summary>
    /// <param name="score">The score.</param>
    /// <returns>The rounded score.</returns>
    public static double Round(double score) => Math.Round(score, 4, MidpointRounding.AwayFromZero);

    /// <summary>The report as one JSON document: the totals, each metric, and each case with its metrics.</summary>
    /// <returns>The JSON.</returns>
    public string ToJson()
    {
        var metrics = new JsonArray([.. Metrics.Select(m => (JsonNode)new JsonObject
        {
            ["name"] = m.Name,
            ["cases"] = m.Cases,
            ["passed"] = m.Passed,
            ["score"] = Round(m.Score),
        })]);
        var cases = new JsonArray([.. Cases.Select(c => (JsonNode)new JsonObject
        {
            ["case"] = c.Case,
            ["tags"] = new JsonArray([.. c.Tags.Select(t => (JsonNode)JsonValue.Create(t))]),
            ["run"] = c.Run?.ToString(),
            ["status"] = c.Status?.ToString(),
            ["endReason"] = c.EndReason?.ToString(),
            ["score"] = Round(c.Score),
            ["passed"] = c.Passed,
            ["steps"] = c.Steps,
            ["inputTokens"] = c.InputTokens,
            ["outputTokens"] = c.OutputTokens,
            ["cost"] = c.Cost,
            ["currency"] = c.Currency,
            ["output"] = c.Output,
            ["error"] = c.Error,
            ["metrics"] = new JsonArray([.. c.Metrics.Select(m => (JsonNode)new JsonObject
            {
                ["name"] = m.Name,
                ["passed"] = m.Passed,
                ["value"] = m.Value,
                ["reason"] = m.Reason,
            })]),
        })]);
        return new JsonObject
        {
            ["format"] = FormatVersion,
            ["set"] = Set,
            ["agent"] = Agent,
            ["execution"] = Execution,
            ["createdAt"] = CreatedAt.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
            ["score"] = Round(Score),
            ["cases"] = Cases.Count,
            ["passed"] = Passed,
            ["failed"] = Failed,
            ["usage"] = new JsonObject
            {
                ["steps"] = Steps,
                ["inputTokens"] = InputTokens,
                ["outputTokens"] = OutputTokens,
                ["cost"] = Cost,
                ["currency"] = Currency,
            },
            ["metrics"] = metrics,
            ["results"] = cases,
        }.ToJsonString(Indented).ReplaceLineEndings("\n");
    }

    /// <summary>The report as Markdown: the totals, a table of the metrics, a table of the cases, and what differed in each case that failed.</summary>
    /// <returns>The Markdown.</returns>
    public string ToMarkdown()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"# Evaluation of `{Agent}` on `{Set}`").Append('\n').Append('\n');
        text.Append(CultureInfo.InvariantCulture, $"Score **{Format(Score)}**: {Passed} of {Cases.Count} case(s) passed. Execution `{Execution}`, {CreatedAt.ToUniversalTime():yyyy-MM-ddTHH:mm:ssZ}.")
            .Append('\n').Append('\n');
        text.Append(CultureInfo.InvariantCulture, $"Usage: {Steps} step(s), {InputTokens} input and {OutputTokens} output token(s), cost {(Cost is { } cost ? $"{cost} {Currency}" : "unknown")}.")
            .Append('\n').Append('\n');
        text.Append("## Metrics\n\n| Metric | Cases | Passed | Score |\n|---|---:|---:|---:|\n");
        foreach (var metric in Metrics)
        {
            text.Append(CultureInfo.InvariantCulture, $"| {Cell(metric.Name)} | {metric.Cases} | {metric.Passed} | {Format(metric.Score)} |").Append('\n');
        }

        text.Append("\n## Cases\n\n| Case | Tags | End | Score | Steps | Tokens | Cost |\n|---|---|---|---:|---:|---:|---:|\n");
        foreach (var result in Cases)
        {
            var end = result.Status is { } status ? $"{status} ({result.EndReason})" : "no run";
            var runCost = result.Cost is { } value ? value.ToString(CultureInfo.InvariantCulture) : "unknown";
            text.Append(CultureInfo.InvariantCulture,
                $"| {Cell(result.Case)} | {Cell(string.Join(", ", result.Tags))} | {end} | {Format(result.Score)} | {result.Steps} | {result.InputTokens + result.OutputTokens} | {runCost} |").Append('\n');
        }

        var failures = Cases.Where(c => !c.Passed).ToList();
        if (failures.Count > 0)
        {
            text.Append("\n## Failures\n");
            foreach (var failure in failures)
            {
                text.Append('\n').Append(CultureInfo.InvariantCulture, $"### {failure.Case}").Append('\n').Append('\n');
                if (failure.Error is { } error)
                {
                    text.Append(CultureInfo.InvariantCulture, $"{error}").Append('\n').Append('\n');
                }

                foreach (var metric in failure.Metrics.Where(m => !m.Passed))
                {
                    text.Append(CultureInfo.InvariantCulture, $"- **{metric.Name}**: {metric.Reason ?? "failed."}").Append('\n');
                }
            }
        }

        return text.ToString();
    }

    /// <summary>The results as the library's scenario runs: one scenario for each case, named <c>&lt;set&gt;.&lt;case&gt;</c>, in this execution.</summary>
    /// <returns>The scenario runs.</returns>
    public IReadOnlyList<ScenarioRunResult> ToScenarioRunResults() =>
        [.. Cases.Select(c => new ScenarioRunResult($"{Set}.{c.Case}", "1", Execution, CreatedAt.UtcDateTime, c.Messages, c.Response, c.Evaluation, chatDetails: null, tags: c.Tags))];

    /// <summary>Writes the results to the library's reporting store, such as a <c>DiskBasedResultStore</c>, which its tools render.</summary>
    /// <param name="store">The store.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>A task that completes when the results are written.</returns>
    public ValueTask WriteToAsync(IEvaluationResultStore store, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        return store.WriteResultsAsync(ToScenarioRunResults(), ct);
    }

    /// <summary>Writes <c>&lt;name&gt;.json</c> and <c>&lt;name&gt;.md</c> to a folder.</summary>
    /// <param name="folder">The folder, created where it does not exist.</param>
    /// <param name="name">The files' name; the set's when null.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The two files' paths.</returns>
    public async Task<(string Json, string Markdown)> SaveAsync(string folder, string? name = null, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        Directory.CreateDirectory(folder);
        var json = Path.Combine(folder, (name ?? Set) + ".json");
        var markdown = Path.Combine(folder, (name ?? Set) + ".md");
        await File.WriteAllTextAsync(json, ToJson() + "\n", ct);
        await File.WriteAllTextAsync(markdown, ToMarkdown(), ct);
        return (json, markdown);
    }

    private static string Format(double score) => Round(score).ToString("0.0000", CultureInfo.InvariantCulture);

    private static string Cell(string text) => text.Replace("|", "\\|", StringComparison.Ordinal).ReplaceLineEndings(" ");
}

/// <summary>One metric over the cases of a report.</summary>
/// <param name="Name">The metric's name.</param>
/// <param name="Cases">The cases that have it.</param>
/// <param name="Passed">The cases in which it passed.</param>
public sealed record EvaluationMetricSummary(string Name, int Cases, int Passed)
{
    /// <summary>The share of the cases in which it passed.</summary>
    public double Score => Cases == 0 ? 0 : (double)Passed / Cases;
}
