using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.DurabilityTests.Scenarios;

namespace Prism.Agents.DurabilityTests;

/// <summary>Runs a reference scenario once without a fault, records every write in order, and yields one case for each: the process that makes
/// the write is killed just before it, or just after it is durable, another process resumes the run, and the outcome is checked against the
/// clean run (plan 05, WP-4.13). The writes of every scenario are committed in <c>enumerated-writes.txt</c>, so that a write that no case
/// covers fails the suite until the list is reviewed and updated (with <c>PRISM_AGENTS_UPDATE_WRITES=1</c>).</summary>
public static class WriteEnumerator
{
    public const string ListFile = "enumerated-writes.txt";

    /// <summary>The run without a fault, and its enumerated writes.</summary>
    public static async Task<CaseOutcome> CleanAsync(Func<Task<DurableBackend>> backend, string scenario, CancellationToken ct) =>
        await ScenarioRunner.RunAsync(await backend(), scenario, new FaultPlan(), ct);

    /// <summary>The cases of the writes: each write, before and after.</summary>
    public static IEnumerable<FaultPlan> Cases(IReadOnlyList<string> points) =>
        points.Distinct(StringComparer.Ordinal).SelectMany(p => new[] { new FaultPlan { At = p, Before = true }, new FaultPlan { At = p, Before = false } });

    /// <summary>Runs every case of a scenario, a few at a time, and returns what does not hold.</summary>
    public static async Task<List<string>> CrashAtEveryWriteAsync(Func<Task<DurableBackend>> backend, string scenario, CaseOutcome clean, int parallel, CancellationToken ct)
    {
        var failures = new List<string>();
        using var slots = new SemaphoreSlim(parallel);
        var cases = Cases(clean.Points).Select(async plan =>
        {
            await slots.WaitAsync(ct);
            try
            {
                var outcome = await ScenarioRunner.RunAsync(await backend(), scenario, plan, ct);
                return outcome.Check(clean).ToList();
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                return [$"{(plan.Before ? "before" : "after")} '{plan.At}': the run did not end within {ScenarioRunner.Patience.TotalSeconds} seconds"];
            }
            finally
            {
                slots.Release();
            }
        }).ToList();
        foreach (var result in await Task.WhenAll(cases))
        {
            failures.AddRange(result);
        }

        return failures;
    }

    /// <summary>The committed writes of a scenario.</summary>
    public static IReadOnlyList<string> Committed(string scenario)
    {
        var lines = File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, ListFile));
        var section = $"[{ReferenceScenarios.ShortName(scenario)}]";
        return [.. lines.SkipWhile(l => l != section).Skip(1).TakeWhile(l => !l.StartsWith('[')).Where(l => l.Length > 0 && !l.StartsWith('#'))];
    }

    /// <summary>Replaces a scenario's section of the committed list in the project's folder.</summary>
    public static void Update(string scenario, IReadOnlyList<string> points)
    {
        var path = SourceList();
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : [];
        var section = $"[{ReferenceScenarios.ShortName(scenario)}]";
        var start = lines.IndexOf(section);
        if (start >= 0)
        {
            var end = lines.FindIndex(start + 1, l => l.StartsWith('['));
            lines.RemoveRange(start, (end < 0 ? lines.Count : end) - start);
        }
        else
        {
            start = lines.Count;
        }

        lines.InsertRange(start, [section, .. points.Distinct(StringComparer.Ordinal), string.Empty]);
        File.WriteAllText(path, string.Join('\n', lines).TrimEnd('\n') + "\n");
    }

    public static bool Updating => Environment.GetEnvironmentVariable("PRISM_AGENTS_UPDATE_WRITES") == "1";

    private static string SourceList()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "Prism.Agents.DurabilityTests.csproj")))
            {
                return Path.Combine(directory.FullName, ListFile);
            }
        }

        throw new InvalidOperationException("The project's folder was not found above the test's output.");
    }
}
