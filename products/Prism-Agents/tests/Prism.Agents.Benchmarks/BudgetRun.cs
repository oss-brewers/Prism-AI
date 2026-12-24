using System.Diagnostics;
using System.Diagnostics.Metrics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Agents.Diagnostics;
using Prism.Agents.Events;

namespace Prism.Agents.Benchmarks;

/// <summary>The budget run of the perf tier (design 13, section 9): NFR-PERF-1, the runtime's overhead of each step with the in-memory stores, read
/// from the runtime's own instrument <c>prism.agents.step.overhead</c> (a step's time less its time in the model and in tools) over runs of
/// <see cref="BenchAgent.ToolSteps"/> tool steps and an answer; and NFR-PERF-2, the delay from a streamed update's production by the model to
/// its arrival at the caller's enumerator, with no update delivered after a later one. Each is judged against
/// <c>build/reference-deployment/budgets.json</c> at its percentile, and the report (budgets, results, environment, commit) is written as JSON.</summary>
public static class BudgetRun
{
    public static async Task<int> RunAsync(string reportPath, string budgetsPath, bool reference, TextWriter output)
    {
        var budgets = JsonNode.Parse(await File.ReadAllTextAsync(budgetsPath))!["measures"]!;
        using var overhead = new HistogramListener(PrismAgentsTelemetry.Name, PrismAgentsTelemetryNames.Metrics.StepOverhead);
        await using var agent = await BenchAgent.StartAsync();

        // NFR-PERF-1: warm, then measured.
        for (var i = 0; i < 30; i++)
        {
            var warm = await agent.Runner.RunAsync(BenchAgent.Request(), CancellationToken.None);
            if (warm.Status != Runs.RunStatus.Completed || warm.ModelCalls.Count != BenchAgent.ToolSteps + 1)
            {
                throw new InvalidOperationException($"The bench agent's run ended {warm.Status} ({warm.EndReason}) after {warm.ModelCalls.Count} model calls: {warm.Output}.");
            }
        }

        overhead.Clear();
        var watch = Stopwatch.StartNew();
        for (var i = 0; i < 300; i++)
        {
            await agent.Runner.RunAsync(BenchAgent.Request(), CancellationToken.None);
        }

        var steps = overhead.Values;
        var stepRate = steps.Count / watch.Elapsed.TotalSeconds;

        // NFR-PERF-2: warm, then measured.
        var delays = new List<double>();
        var late = 0;
        for (var i = 0; i < 220; i++)
        {
            long last = 0;
            await foreach (var e in agent.Runner.RunStreamingAsync(BenchAgent.Request(BenchAgent.Stream), CancellationToken.None))
            {
                if (e is RunEndedEvent ended && ended.Status != Runs.RunStatus.Completed)
                {
                    throw new InvalidOperationException($"The streamed run ended {ended.Status}: {ended.Error?.Code} {ended.Error?.Message}.");
                }

                if (e is not ContentDeltaEvent delta)
                {
                    continue;
                }

                var arrived = Stopwatch.GetTimestamp();
                foreach (var stamp in BenchAgent.Stamps(delta.Text))
                {
                    if (i >= 20)
                    {
                        delays.Add(Stopwatch.GetElapsedTime(stamp, arrived).TotalMilliseconds);
                        late += stamp < last ? 1 : 0;
                    }

                    last = Math.Max(last, stamp);
                }
            }
        }

        var results = new JsonArray
        {
            Result("StepOverhead", budgets, steps, output, $"{steps.Count} steps, {stepRate:F0} steps/s on one caller"),
            Result("StreamingLatency", budgets, delays, output, $"{delays.Count} deltas, {late} delivered after a later one", extraFailure: late > 0),
        };
        var failed = results.Count(r => r!["passed"]!.GetValue<bool>() == false);
        var report = new JsonObject
        {
            ["format"] = 1,
            ["kind"] = reference ? "reference deployment" : "local, not the reference deployment",
            ["at"] = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            ["environment"] = Environment(),
            ["results"] = results,
        };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
        await File.WriteAllTextAsync(reportPath, report.ToJsonString(new JsonSerializerOptions { WriteIndented = true }).ReplaceLineEndings("\n") + "\n");
        output.WriteLine($"Report written to {reportPath}; {failed} measure(s) outside budget{(reference ? string.Empty : " (local, reported and not enforced)")}.");
        return reference && failed > 0 ? 1 : 0;
    }

    /// <summary>Compares two reports: a measure whose percentile is more than the regression limit of <c>budgets.json</c> above the previous
    /// report's fails (design 13, section 9, the regression row).</summary>
    public static int Compare(string previousPath, string currentPath, string budgetsPath, TextWriter output)
    {
        var limit = JsonNode.Parse(File.ReadAllText(budgetsPath))!["regression"]!.GetValue<double>();
        var previous = Measures(previousPath);
        var failures = 0;
        foreach (var (name, value) in Measures(currentPath))
        {
            if (!previous.TryGetValue(name, out var before) || before <= 0)
            {
                output.WriteLine($"NEW  {name}: {value:F3} ms");
                continue;
            }

            var change = value / before - 1;
            var ok = change <= limit;
            failures += ok ? 0 : 1;
            output.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}: {value:F3} ms against {before:F3} ms ({change * 100:+0;-0}%, limit +{limit * 100:F0}%)");
        }

        return failures == 0 ? 0 : 1;
    }

    private static Dictionary<string, double> Measures(string path) =>
        JsonNode.Parse(File.ReadAllText(path))!["results"]!.AsArray().ToDictionary(r => r!["measure"]!.GetValue<string>(), r => r!["value"]!.GetValue<double>(), StringComparer.Ordinal);

    private static JsonObject Result(string measure, JsonNode budgets, List<double> values, TextWriter output, string detail, bool extraFailure = false)
    {
        var budget = budgets[measure]!;
        var percentile = budget["percentile"]!.GetValue<int>();
        var limit = budget["budgetMs"]!.GetValue<double>();
        var value = Percentile(values, percentile / 100.0);
        var passed = values.Count > 0 && value <= limit && !extraFailure;
        output.WriteLine($"{(passed ? "PASS" : "FAIL")} {measure} ({budget["requirement"]}): p50 {Percentile(values, 0.5):F3} ms, p{percentile} {value:F3} ms, p99 {Percentile(values, 0.99):F3} ms, max {(values.Count == 0 ? 0 : values.Max()):F3} ms (budget {limit} ms); {detail}");
        return new JsonObject
        {
            ["measure"] = measure,
            ["requirement"] = budget["requirement"]!.GetValue<string>(),
            ["percentile"] = percentile,
            ["value"] = Math.Round(value, 4),
            ["p50"] = Math.Round(Percentile(values, 0.5), 4),
            ["p99"] = Math.Round(Percentile(values, 0.99), 4),
            ["samples"] = values.Count,
            ["budgetMs"] = limit,
            ["passed"] = passed,
            ["detail"] = detail,
        };
    }

    public static double Percentile(IReadOnlyCollection<double> values, double share)
    {
        if (values.Count == 0)
        {
            return 0;
        }

        var sorted = values.Order().ToList();
        return sorted[(int)Math.Min(sorted.Count - 1, Math.Ceiling(sorted.Count * share) - 1)];
    }

    private static JsonObject Environment() => new()
    {
        ["machine"] = System.Environment.MachineName.Length > 0 ? "workstation" : "unknown",
        ["os"] = RuntimeInformation.OSDescription,
        ["architecture"] = RuntimeInformation.OSArchitecture.ToString(),
        ["processors"] = System.Environment.ProcessorCount,
        ["runtime"] = RuntimeInformation.FrameworkDescription,
        ["configuration"] = typeof(BudgetRun).Assembly.GetCustomAttributes(false).OfType<DebuggableAttribute>().Any(d => d.IsJITOptimizerDisabled) ? "Debug" : "Release",
        ["commit"] = Commit(),
        ["stores"] = "in memory",
    };

    private static string Commit()
    {
        if (System.Environment.GetEnvironmentVariable("PRISM_AGENTS_COMMIT") is { Length: > 0 } given)
        {
            return given;
        }

        try
        {
            using var git = Process.Start(new ProcessStartInfo("git", "rev-parse HEAD") { RedirectStandardOutput = true, UseShellExecute = false })!;
            var head = git.StandardOutput.ReadToEnd().Trim();
            git.WaitForExit();
            var dirty = Process.Start(new ProcessStartInfo("git", "status --porcelain") { RedirectStandardOutput = true, UseShellExecute = false })!;
            var changes = dirty.StandardOutput.ReadToEnd().Trim();
            dirty.WaitForExit();
            dirty.Dispose();
            return head + (changes.Length > 0 ? " with uncommitted changes" : string.Empty);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return "unknown";
        }
    }

    /// <summary>Collects the values one histogram of a meter records.</summary>
    private sealed class HistogramListener : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly List<double> _values = [];
        private readonly Lock _gate = new();

        public HistogramListener(string meter, string instrument)
        {
            _listener.InstrumentPublished = (published, listener) =>
            {
                if (published.Meter.Name == meter && published.Name == instrument)
                {
                    listener.EnableMeasurementEvents(published);
                }
            };
            _listener.SetMeasurementEventCallback<double>((_, value, _, _) =>
            {
                lock (_gate)
                {
                    _values.Add(value);
                }
            });
            _listener.Start();
        }

        public List<double> Values
        {
            get
            {
                lock (_gate)
                {
                    return [.. _values];
                }
            }
        }

        public void Clear()
        {
            lock (_gate)
            {
                _values.Clear();
            }
        }

        public void Dispose() => _listener.Dispose();
    }
}
