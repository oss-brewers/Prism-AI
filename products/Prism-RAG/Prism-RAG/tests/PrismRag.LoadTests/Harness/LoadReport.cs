using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PrismRag.LoadTests.Harness;

/// <summary>A gate as a run measured it.</summary>
/// <param name="Gate">The gate.</param>
/// <param name="Measured">The value measured; NaN when it could not be.</param>
/// <param name="Enforced">Whether the profile fails the run when the gate fails.</param>
public sealed record GateResult(NfrGate Gate, double Measured, bool Enforced)
{
    /// <summary>Whether the value meets the target.</summary>
    public bool Passed => Gate.Passes(Measured);
}

/// <summary>
/// What one scenario measured: its gates and the figures behind them. It is written to
/// <c>artifacts/perf/&lt;profile&gt;/&lt;scenario&gt;.json</c>, with a line a gate in that folder's <c>summary.md</c>, which
/// the pipelines publish.
/// </summary>
/// <param name="scenario">The scenario's name.</param>
/// <param name="profile">The profile it ran with.</param>
public sealed class LoadReport(string scenario, LoadProfile profile)
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web) { WriteIndented = true, NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
    private readonly List<GateResult> _results = [];
    private readonly SortedDictionary<string, object> _notes = new(StringComparer.Ordinal);

    /// <summary>The scenario.</summary>
    public string Scenario { get; } = scenario;

    /// <summary>The profile.</summary>
    public LoadProfile Profile { get; } = profile;

    /// <summary>The gates measured.</summary>
    public IReadOnlyList<GateResult> Results => _results;

    /// <summary>The figures noted.</summary>
    public IReadOnlyDictionary<string, object> Notes => _notes;

    /// <summary>The enforced gates that failed, each as a sentence.</summary>
    public IReadOnlyList<string> Failures => [.. _results.Where(result => result.Enforced && !result.Passed).Select(Describe)];

    /// <summary>The folder reports are written to: <c>PRISM_RAG_LOAD_REPORTS</c>, or <c>artifacts/perf/&lt;profile&gt;</c> of the solution.</summary>
    public static string Folder(LoadProfile profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        if (Environment.GetEnvironmentVariable("PRISM_RAG_LOAD_REPORTS") is { Length: > 0 } configured)
        {
            return Path.Combine(configured, profile.Name);
        }

        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "PrismRag.slnx")))
        {
            folder = folder.Parent;
        }

        return Path.Combine(folder?.FullName ?? AppContext.BaseDirectory, "artifacts", "perf", profile.Name);
    }

    /// <summary>Records a gate's measured value.</summary>
    public GateResult Gate(NfrGate gate, double measured)
    {
        ArgumentNullException.ThrowIfNull(gate);
        var result = new GateResult(gate, measured, Profile.Enforces(gate));
        _results.Add(result);
        return result;
    }

    /// <summary>Records a figure behind the gates.</summary>
    public void Note(string name, object value) => _notes[name] = value;

    /// <summary>Notes an operation's counts and latencies.</summary>
    public void Note(string name, OperationStats stats)
    {
        ArgumentNullException.ThrowIfNull(stats);
        Note($"{name}.attempts", stats.Attempts);
        Note($"{name}.succeeded", stats.Succeeded);
        Note($"{name}.throttled", stats.Throttled);
        Note($"{name}.errors", stats.Attempts - stats.Succeeded - stats.Throttled);
        if (stats.Errors.Count > 0)
        {
            Note($"{name}.errorKinds", string.Join("; ", stats.Errors.Select(error => $"{error.Key} ×{error.Value}")));
        }
        if (stats.Latency.Count > 0)
        {
            foreach (var percentile in new[] { 50, 95, 99 })
            {
                Note(string.Create(CultureInfo.InvariantCulture, $"{name}.p{percentile}Ms"), Math.Round(stats.Latency.Percentile(percentile), 2));
            }
        }
    }

    /// <summary>Writes the report, and adds its gates to the folder's summary; the path of the report.</summary>
    public async Task<string> WriteAsync(string folder, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, $"{Scenario}.json");
        var document = new
        {
            scenario = Scenario,
            profile = Profile.Name,
            gates = _results.Select(result => new
            {
                requirement = result.Gate.Requirement,
                name = result.Gate.Name,
                target = result.Gate.Target,
                measured = double.IsNaN(result.Measured) ? (double?)null : Math.Round(result.Measured, 3),
                passed = result.Passed,
                enforced = result.Enforced,
            }),
            notes = _notes,
        };
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(document, _json), cancellationToken).ConfigureAwait(false);

        var summary = Path.Combine(folder, "summary.md");
        var lines = new StringBuilder();
        if (!File.Exists(summary))
        {
            lines.AppendLine(CultureInfo.InvariantCulture, $"# Load runs, profile {Profile.Name}").AppendLine()
                .AppendLine("| Scenario | Requirement | Gate | Target | Measured | Result |")
                .AppendLine("|---|---|---|---|---|---|");
        }

        foreach (var result in _results)
        {
            var verdict = result.Passed ? "pass" : result.Enforced ? "**fail**" : "fail (reported)";
            lines.AppendLine(CultureInfo.InvariantCulture, $"| {Scenario} | {result.Gate.Requirement} | {result.Gate.Name} | {result.Gate.Target} | {Format(result.Measured)} | {verdict} |");
        }

        await File.AppendAllTextAsync(summary, lines.ToString(), cancellationToken).ConfigureAwait(false);
        return path;
    }

    private static string Describe(GateResult result) => string.Create(
        CultureInfo.InvariantCulture,
        $"{result.Gate.Requirement} {result.Gate.Name}: measured {Format(result.Measured)} {result.Gate.Unit}, target {result.Gate.Target}");

    private static string Format(double value) => double.IsNaN(value) ? "not measured" : value.ToString("0.###", CultureInfo.InvariantCulture);
}
