using System.Globalization;
using System.Text.Json;

namespace PrismRag.Evaluation;

/// <summary>What <c>run</c> is asked to do.</summary>
/// <param name="Suite">The suite file.</param>
/// <param name="Mode">How the models are reached.</param>
/// <param name="Recordings">The folder of the recording a run writes or replays.</param>
/// <param name="Baseline">The baseline file.</param>
/// <param name="Reports">The folder the reports go to.</param>
/// <param name="UpdateBaseline">Whether the run's scores become the suite's baseline, for a reviewed change.</param>
/// <param name="Search">The search store the platform runs on, as <see cref="SearchStores"/> names it.</param>
public sealed record RunOptions(string Suite, EvaluationMode Mode, string Recordings, string Baseline, string Reports, bool UpdateBaseline, string Search = SearchStores.Memory)
{
    /// <summary>The retrieval strategy the run evaluates (C5.9); <c>hybrid</c> by default, gated against the requirements and its baseline.</summary>
    public string Strategy { get; init; } = "hybrid";

    /// <summary>The retrieval template the run evaluates, if any (C5.9).</summary>
    public string? Template { get; init; }
}

/// <summary>
/// The commands of the harness: <c>run</c> evaluates a suite and compares it with the baseline, failing on a regression
/// (exit code 1); <c>generate-corpus</c> writes the MVP corpus.
/// </summary>
public static class EvaluationCommand
{
    /// <summary>Runs a suite on a platform started for it, writes its reports, and answers whether it passed.</summary>
    public static async Task<bool> RunAsync(RunOptions options, TextWriter output, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        var suite = EvaluationSuite.Load(options.Suite);
        var corpus = Corpus.Load(suite);
        using var session = EvaluationSession.Create(options.Mode, new Recording(options.Recordings), options.Mode == EvaluationMode.Record ? EvaluationProvider.FromEnvironment() : null);
        EvaluationRun run;
        var search = options.Search != SearchStores.Memory ? options.Search : suite.Search ?? SearchStores.Memory;
        await using (var host = await EvaluationHost.StartAsync(session.Models, session.Provider, cancellationToken, search).ConfigureAwait(false))
        {
            var target = new ApiEvaluationTarget(host.Client, TimeProvider.System, options.Strategy == "hybrid" && options.Template is null ? null : options.Strategy, options.Template);
            var runner = new EvaluationRunner(target, session.Judge, session.ModeName, options.Strategy);
            run = await runner.RunAsync(suite, corpus, cancellationToken).ConfigureAwait(false);
        }

        session.Save();
        return Report(run.Report, options, output);
    }

    /// <summary>Compares a report with the baseline, writes the reports, updates the baseline when asked, and says what it found.</summary>
    public static bool Report(EvaluationReport report, RunOptions options, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(report);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(output);
        var baselines = BaselineFile.Load(options.Baseline);
        var comparison = baselines.Suites.TryGetValue(report.BaselineKey, out var baseline) ? BaselineComparer.Compare(baseline, report) : null;
        var (json, html) = report.Write(options.Reports, comparison);
        output.WriteLine($"Suite {report.Suite}, strategy {report.Strategy}, mode {report.Mode}, judge {report.Judge}: {report.Cases.Count} cases.");
        foreach (var (metric, value) in report.Metrics)
        {
            var target = report.Targets.TryGetValue(metric, out var goal) ? string.Create(CultureInfo.InvariantCulture, $" (target {goal:0.00})") : string.Empty;
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {metric}: {value:0.0000}{target}"));
        }

        foreach (var below in report.BelowTarget)
        {
            output.WriteLine($"Below its target: {below}.");
        }

        foreach (var (figure, value) in report.Cost)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  {figure}: {value}"));
        }

        output.WriteLine($"Reports: {json}, {html}.");
        if (options.UpdateBaseline)
        {
            baselines.With(report.BaselineKey, SuiteBaseline.Of(report)).Save(options.Baseline);
            output.WriteLine($"The baseline of {report.BaselineKey} in {options.Baseline} is now this run's.");
            return true;
        }

        if (comparison is null)
        {
            output.WriteLine($"{options.Baseline} has no baseline for {report.BaselineKey}; write one with --update-baseline.");
            return true;
        }

        foreach (var change in comparison.Regressions)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Regression: {change.Metric} fell from {change.Before:0.0000} to {change.After:0.0000}."));
        }

        foreach (var metric in comparison.Missing)
        {
            output.WriteLine($"Missing: the run has no {metric}, which the baseline holds.");
        }

        foreach (var change in comparison.CaseRegressions)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"  case {change.Case}: {change.Metric} {change.Before:0.0000} -> {change.After:0.0000}"));
        }

        foreach (var change in comparison.Improvements)
        {
            output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"Improvement: {change.Metric} rose from {change.Before:0.0000} to {change.After:0.0000}; update the baseline in a reviewed change."));
        }

        output.WriteLine(comparison.Passed ? "The quality gate passed." : "The quality gate failed (NFR-QUAL-008).");
        return comparison.Passed;
    }

    /// <summary>Reads the options of <c>run</c>; paths are relative to the current folder.</summary>
    public static RunOptions Parse(IReadOnlyList<string> arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        string Value(string name, string fallback)
        {
            var at = arguments.ToList().IndexOf(name);
            return at >= 0 && at + 1 < arguments.Count ? arguments[at + 1] : fallback;
        }

        var mode = Value("--mode", "offline");
        if (!Enum.TryParse<EvaluationMode>(mode, ignoreCase: true, out var parsed))
        {
            throw new ArgumentException($"The mode is offline, record or replay, not {mode}.", nameof(arguments));
        }

        return new RunOptions(
            Path.GetFullPath(Value("--suite", Path.Combine("tests", "eval", "suites", "mvp.json"))),
            parsed,
            Path.GetFullPath(Value("--recordings", Path.Combine("tests", "eval", "recordings"))),
            Path.GetFullPath(Value("--baseline", Path.Combine("tests", "eval", "baseline.json"))),
            Path.GetFullPath(Value("--reports", Path.Combine("artifacts", "eval"))),
            arguments.Contains("--update-baseline"),
            Value("--search", SearchStores.Memory))
        {
            Strategy = Value("--strategy", "hybrid"),
            Template = arguments.Contains("--template") ? Value("--template", string.Empty) : null,
        };
    }
}

/// <summary>The console entry of the harness.</summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        ArgumentNullException.ThrowIfNull(args);
        try
        {
            switch (args.FirstOrDefault())
            {
                case "run":
                    return await EvaluationCommand.RunAsync(EvaluationCommand.Parse(args), Console.Out, CancellationToken.None).ConfigureAwait(false) ? 0 : 1;
                case "compare":
                    if (args.Length < 3)
                    {
                        throw new ArgumentException("compare needs two report files.");
                    }

                    var first = JsonSerializer.Deserialize<EvaluationReport>(await File.ReadAllTextAsync(args[1]).ConfigureAwait(false), EvaluationSuite.Json)!;
                    var second = JsonSerializer.Deserialize<EvaluationReport>(await File.ReadAllTextAsync(args[2]).ConfigureAwait(false), EvaluationSuite.Json)!;
                    foreach (var line in EvaluationComparison.Of(first, second).Lines())
                    {
                        await Console.Out.WriteLineAsync(line).ConfigureAwait(false);
                    }

                    return 0;
                case "generate-corpus":
                    var folder = Path.GetFullPath(args.Length > 2 && args[1] == "--out" ? args[2] : Path.Combine("tests", "fixtures", "corpus"));
                    CorpusGenerator.Write(folder);
                    await Console.Out.WriteLineAsync($"Wrote the corpus to {folder}.").ConfigureAwait(false);
                    return 0;
                default:
                    await Console.Error.WriteLineAsync("Usage: run [--suite file] [--mode offline|record|replay] [--recordings folder] [--baseline file] [--reports folder] [--update-baseline] [--search memory|postgres|qdrant] [--strategy name] [--template reference]").ConfigureAwait(false);
                    await Console.Error.WriteLineAsync("       compare first-report.json second-report.json").ConfigureAwait(false);
                    await Console.Error.WriteLineAsync("       generate-corpus [--out folder]").ConfigureAwait(false);
                    return 2;
            }
        }
        catch (ArgumentException failure)
        {
            await Console.Error.WriteLineAsync(failure.Message).ConfigureAwait(false);
            return 2;
        }
    }
}
