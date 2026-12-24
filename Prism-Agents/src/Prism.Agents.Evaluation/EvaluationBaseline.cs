using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prism.Agents.Evaluation;

/// <summary>A committed record of an evaluation's scores, which a later report is compared with (design 13, section 7; EVL-4): the set's score,
/// and each case's score with the metrics that passed. A report whose score falls more than a tolerance below the baseline's, or that lacks a case
/// of the baseline, is a regression; the comparison names the cases that got worse. An improvement passes, and its report becomes the new
/// baseline with <see cref="BaselineComparison.UpdatedBaseline"/>.</summary>
public sealed class EvaluationBaseline
{
    /// <summary>The version of the file's form.</summary>
    public const int FormatVersion = 1;

    private static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, IndentSize = 2, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    /// <summary>Creates a baseline.</summary>
    /// <param name="set">The set's name.</param>
    /// <param name="agent">The agent.</param>
    /// <param name="score">The set's score.</param>
    /// <param name="cases">Each case's score and the names of the metrics that passed in it.</param>
    public EvaluationBaseline(string set, string agent, double score, IEnumerable<BaselineCase> cases)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(set);
        ArgumentException.ThrowIfNullOrWhiteSpace(agent);
        ArgumentNullException.ThrowIfNull(cases);
        Set = set;
        Agent = agent;
        Score = EvaluationReport.Round(score);
        Cases = [.. cases];
    }

    /// <summary>The set's name.</summary>
    public string Set { get; }

    /// <summary>The agent.</summary>
    public string Agent { get; }

    /// <summary>The set's score, rounded to four decimals.</summary>
    public double Score { get; }

    /// <summary>The cases, in the set's order.</summary>
    public IReadOnlyList<BaselineCase> Cases { get; }

    /// <summary>The baseline of a report.</summary>
    /// <param name="report">The report.</param>
    /// <returns>The baseline.</returns>
    public static EvaluationBaseline FromReport(EvaluationReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return new EvaluationBaseline(report.Set, report.Agent, report.Score,
            report.Cases.Select(c => new BaselineCase(c.Case, EvaluationReport.Round(c.Score), [.. c.Metrics.Where(m => m.Passed).Select(m => m.Name)],
                [.. c.Metrics.Where(m => !m.Passed).Select(m => m.Name)])));
    }

    /// <summary>Reads a baseline from its JSON.</summary>
    /// <param name="json">The JSON.</param>
    /// <returns>The baseline.</returns>
    /// <exception cref="InvalidDataException">The JSON is not a baseline of a known format.</exception>
    public static EvaluationBaseline FromJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        try
        {
            var root = JsonNode.Parse(json)?.AsObject() ?? throw new InvalidDataException("A baseline is a JSON object.");
            var format = root["format"]?.GetValue<int>();
            if (format != FormatVersion)
            {
                throw new InvalidDataException(string.Create(CultureInfo.InvariantCulture, $"The baseline's format is {format?.ToString(CultureInfo.InvariantCulture) ?? "not given"}; this version reads {FormatVersion}."));
            }

            var cases = (root["cases"]?.AsArray() ?? []).Select(c => new BaselineCase(
                c!["case"]!.GetValue<string>(),
                c["score"]!.GetValue<double>(),
                [.. (c["passed"]?.AsArray() ?? []).Select(m => m!.GetValue<string>())],
                [.. (c["failed"]?.AsArray() ?? []).Select(m => m!.GetValue<string>())]));
            return new EvaluationBaseline(root["set"]!.GetValue<string>(), root["agent"]!.GetValue<string>(), root["score"]!.GetValue<double>(), cases);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException or FormatException or ArgumentException)
        {
            throw new InvalidDataException($"The baseline is not valid: {e.Message}", e);
        }
    }

    /// <summary>Reads a baseline from a file.</summary>
    /// <param name="path">The file.</param>
    /// <param name="ct">Cancels the reading.</param>
    /// <returns>The baseline.</returns>
    /// <exception cref="InvalidDataException">The file is not a baseline.</exception>
    public static async Task<EvaluationBaseline> LoadAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return FromJson(await File.ReadAllTextAsync(path, ct));
    }

    /// <summary>The baseline as JSON, stable for given scores, to be committed beside the set.</summary>
    /// <returns>The JSON.</returns>
    public string ToJson() => new JsonObject
    {
        ["format"] = FormatVersion,
        ["set"] = Set,
        ["agent"] = Agent,
        ["score"] = Score,
        ["cases"] = new JsonArray([.. Cases.Select(c => (JsonNode)new JsonObject
        {
            ["case"] = c.Case,
            ["score"] = c.Score,
            ["passed"] = new JsonArray([.. c.Passed.Select(m => (JsonNode)JsonValue.Create(m))]),
            ["failed"] = new JsonArray([.. c.Failed.Select(m => (JsonNode)JsonValue.Create(m))]),
        })]),
    }.ToJsonString(Indented).ReplaceLineEndings("\n");

    /// <summary>Writes the baseline to a file.</summary>
    /// <param name="path">The file.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>A task that completes when the file is written.</returns>
    public Task SaveAsync(string path, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (Path.GetDirectoryName(Path.GetFullPath(path)) is { } folder)
        {
            Directory.CreateDirectory(folder);
        }

        return File.WriteAllTextAsync(path, ToJson() + "\n", ct);
    }

    /// <summary>Compares a report with the baseline.</summary>
    /// <param name="report">The report.</param>
    /// <param name="tolerance">How far the set's score may fall below the baseline's, from 0 to 1, before it is a regression; none by default,
    /// which suits an evaluation replayed from cassettes. A live evaluation, whose models vary, takes some.</param>
    /// <returns>The comparison.</returns>
    public BaselineComparison Compare(EvaluationReport report, double tolerance = 0)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentOutOfRangeException.ThrowIfLessThan(tolerance, 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(tolerance, 1);
        var now = report.Cases.ToDictionary(c => c.Case, StringComparer.Ordinal);
        var before = Cases.ToDictionary(c => c.Case, StringComparer.Ordinal);
        var regressions = new List<BaselineCaseChange>();
        var improvements = new List<BaselineCaseChange>();
        foreach (var baseline in Cases)
        {
            if (!now.TryGetValue(baseline.Case, out var result))
            {
                continue;
            }

            var score = EvaluationReport.Round(result.Score);
            var failing = result.Metrics.Where(m => !m.Passed).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
            var lost = baseline.Passed.Where(failing.Contains).ToList();
            var gained = baseline.Failed.Where(m => result.Metrics.Any(r => r.Passed && string.Equals(r.Name, m, StringComparison.Ordinal))).ToList();
            if (score < baseline.Score)
            {
                regressions.Add(new BaselineCaseChange(baseline.Case, baseline.Score, score, lost));
            }
            else if (score > baseline.Score)
            {
                improvements.Add(new BaselineCaseChange(baseline.Case, baseline.Score, score, gained));
            }
        }

        return new BaselineComparison(this, report, tolerance, [.. regressions.OrderBy(r => r.After - r.Before)], improvements,
            [.. Cases.Where(c => !now.ContainsKey(c.Case)).Select(c => c.Case)],
            [.. report.Cases.Where(c => !before.ContainsKey(c.Case)).Select(c => c.Case)]);
    }
}

/// <summary>One case of a baseline.</summary>
/// <param name="Case">The case's identifier.</param>
/// <param name="Score">Its score.</param>
/// <param name="Passed">The metrics that passed in it.</param>
/// <param name="Failed">The metrics that failed in it.</param>
public sealed record BaselineCase(string Case, double Score, IReadOnlyList<string> Passed, IReadOnlyList<string> Failed);

/// <summary>A case whose score changed against the baseline.</summary>
/// <param name="Case">The case.</param>
/// <param name="Before">Its score in the baseline.</param>
/// <param name="After">Its score in the report.</param>
/// <param name="Metrics">For a regression, the metrics that passed in the baseline and fail now; for an improvement, the reverse.</param>
public sealed record BaselineCaseChange(string Case, double Before, double After, IReadOnlyList<string> Metrics);

/// <summary>A report compared with a baseline (EVL-4).</summary>
public sealed class BaselineComparison
{
    internal BaselineComparison(EvaluationBaseline baseline, EvaluationReport report, double tolerance, IReadOnlyList<BaselineCaseChange> regressions,
        IReadOnlyList<BaselineCaseChange> improvements, IReadOnlyList<string> missing, IReadOnlyList<string> added)
    {
        Baseline = baseline;
        Report = report;
        Tolerance = tolerance;
        Regressions = regressions;
        Improvements = improvements;
        Missing = missing;
        Added = added;
    }

    /// <summary>The baseline.</summary>
    public EvaluationBaseline Baseline { get; }

    /// <summary>The report.</summary>
    public EvaluationReport Report { get; }

    /// <summary>How far the score may fall before it is a regression.</summary>
    public double Tolerance { get; }

    /// <summary>The report's score, rounded as the baseline's is.</summary>
    public double Score => EvaluationReport.Round(Report.Score);

    /// <summary>The cases whose score fell, worst first.</summary>
    public IReadOnlyList<BaselineCaseChange> Regressions { get; }

    /// <summary>The cases whose score rose.</summary>
    public IReadOnlyList<BaselineCaseChange> Improvements { get; }

    /// <summary>The cases of the baseline that the report lacks: a comparison on fewer cases is no comparison, so these fail it until the
    /// baseline is updated.</summary>
    public IReadOnlyList<string> Missing { get; }

    /// <summary>The cases of the report that the baseline lacks; they do not fail the comparison.</summary>
    public IReadOnlyList<string> Added { get; }

    /// <summary>Whether the set's score fell by more than the tolerance.</summary>
    public bool Regressed => Score < Baseline.Score - Tolerance - 1e-9;

    /// <summary>Whether the report is no worse than the baseline, within the tolerance, on the same cases.</summary>
    public bool Passed => !Regressed && Missing.Count == 0;

    /// <summary>The report as the new baseline.</summary>
    /// <returns>The baseline.</returns>
    public EvaluationBaseline UpdatedBaseline() => EvaluationBaseline.FromReport(Report);

    /// <summary>The comparison in lines of text: the scores, and each case that got worse, got better, is missing or is new.</summary>
    /// <returns>The lines.</returns>
    public IReadOnlyList<string> Describe()
    {
        var lines = new List<string>
        {
            string.Create(CultureInfo.InvariantCulture, $"Score {Score:0.0000} against the baseline's {Baseline.Score:0.0000} (tolerance {Tolerance:0.####}): {(Passed ? "no regression" : Regressed ? "a regression" : "cases are missing")}."),
        };
        lines.AddRange(Regressions.Select(r => string.Create(CultureInfo.InvariantCulture,
            $"  worse: {r.Case} {r.Before:0.0000} -> {r.After:0.0000}{(r.Metrics.Count > 0 ? $"; now failing: {string.Join(", ", r.Metrics)}" : string.Empty)}")));
        lines.AddRange(Improvements.Select(r => string.Create(CultureInfo.InvariantCulture,
            $"  better: {r.Case} {r.Before:0.0000} -> {r.After:0.0000}{(r.Metrics.Count > 0 ? $"; now passing: {string.Join(", ", r.Metrics)}" : string.Empty)}")));
        lines.AddRange(Missing.Select(m => $"  missing: {m}, which the baseline has; update the baseline if it was removed on purpose."));
        lines.AddRange(Added.Select(m => $"  new: {m}, which the baseline lacks."));
        return lines;
    }
}
