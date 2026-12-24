using BenchmarkDotNet.Configs;
using BenchmarkDotNet.Exporters.Json;
using BenchmarkDotNet.Running;

namespace Prism.Agents.Benchmarks;

/// <summary>The perf tier's program (WP-9.1; build/reference-deployment/README.md):
/// <list type="bullet">
/// <item><c>--report &lt;file&gt;</c>: the budget run of NFR-PERF-1 and NFR-PERF-2, which writes the report; with <c>--reference</c>, on the reference
/// deployment, a measure outside its budget exits with 1.</item>
/// <item><c>--compare &lt;previous&gt; &lt;current&gt;</c>: exits with 1 when a measure of the current report regressed beyond the limit.</item>
/// <item>anything else: BenchmarkDotNet's switcher over the micro-benchmarks, in process, such as <c>--filter '*' --job short</c>.</item>
/// </list></summary>
public static class Program
{
    public static async Task<int> Main(string[] args)
    {
        var budgets = Option(args, "--budgets") ?? Path.Combine(Root(), "build", "reference-deployment", "budgets.json");
        if (Option(args, "--report") is { } report)
        {
            return await BudgetRun.RunAsync(report, budgets, args.Contains("--reference") || Environment.GetEnvironmentVariable("PRISM_AGENTS_REFERENCE_DEPLOYMENT") == "1", Console.Out);
        }

        if (Array.IndexOf(args, "--compare") is var at and >= 0 && args.Length > at + 2)
        {
            return BudgetRun.Compare(args[at + 1], args[at + 2], budgets, Console.Out);
        }

        // In process: BenchmarkDotNet 0.15.8 does not recognise .NET 11 for its out-of-process toolchain, which builds a project of its own.
        var switches = args.Contains("--inProcess") ? args : [.. args, "--inProcess"];
        BenchmarkSwitcher.FromAssembly(typeof(Program).Assembly).Run(switches, DefaultConfig.Instance.AddExporter(JsonExporter.Full));
        return 0;
    }

    private static string? Option(string[] args, string name) => Array.IndexOf(args, name) is var at and >= 0 && args.Length > at + 1 ? args[at + 1] : null;

    private static string Root()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Prism.Agents.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? ".";
    }
}
