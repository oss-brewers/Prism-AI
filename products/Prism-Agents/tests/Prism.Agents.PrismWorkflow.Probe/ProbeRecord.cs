using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Prism.Workflows.Core;

namespace Prism.Agents.PrismWorkflow.Probe;

/// <summary>One observation of the probe: the question, what was observed, and the value design 08 relies on (null: recorded only).</summary>
public sealed record ProbeStatement(string Block, string Text, bool Observed, bool? Relied)
{
    /// <summary>The line of the record.</summary>
    public string Line => $"[{(Observed ? "TRUE " : "FALSE")}] {Block}: {Text}";
}

/// <summary>
/// The statements of one question. <see cref="VerifyAsync"/> asserts that each statement the design relies on holds, and that the question's
/// statements are those of the record of the package version (<c>results/&lt;version&gt;/summary.txt</c>). With
/// <c>PRISM_UPDATE_SNAPSHOTS=1</c> it writes the question's lines of the record instead.
/// </summary>
public sealed partial class ProbeStatements(string question, string? variant = null)
{
    private readonly string _block = variant is null ? question : $"{question}/{variant}";

    private static readonly SemaphoreSlim FileLock = new(1, 1);
    private readonly List<ProbeStatement> _statements = [];

    /// <summary>The version of PrismAI.Workflow the probe runs against, without its build metadata.</summary>
    public static string WorkflowVersion { get; } =
        typeof(WorkflowRunner).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

    public IReadOnlyList<ProbeStatement> All => _statements;

    /// <summary>Adds a statement; <paramref name="relied"/> is the value design 08 (as revised by WP-0.6) relies on, or null.</summary>
    public ProbeStatements Add(string text, bool observed, bool? relied = true)
    {
        _statements.Add(new ProbeStatement(_block, text, observed, relied));
        TestContext.Current.TestOutputHelper?.WriteLine(_statements[^1].Line + (relied is { } r && r != observed ? "   <-- design relies on " + r : ""));
        return this;
    }

    public async Task VerifyAsync()
    {
        _statements.Where(s => s.Relied is { } relied && s.Observed != relied).Select(s => s.Line).Should()
            .BeEmpty($"design 08 relies on these statements of {_block} (see ProbeFindings.md)");

        string name = Path.Combine("results", WorkflowVersion, "summary.txt");
        var current = _statements.Select(s => s.Line).ToList();
        if (Environment.GetEnvironmentVariable("PRISM_UPDATE_SNAPSHOTS") == "1")
        {
            await WriteAsync(Path.Combine(SourceFolder(), name), current);
            return;
        }

        string path = Path.Combine(AppContext.BaseDirectory, name);
        File.Exists(path).Should().BeTrue($"a record of PrismAI.Workflow {WorkflowVersion} is committed; run once with PRISM_UPDATE_SNAPSHOTS=1 and review it");
        var recorded = (await File.ReadAllLinesAsync(path)).Where(l => BlockOf(l) == _block).ToList();
        recorded.Except(current).Concat(current.Except(recorded).Select(l => "now: " + l)).Should()
            .BeEmpty($"the probe at PrismAI.Workflow {WorkflowVersion} observes what its record says for {_block}; a difference is a changed answer to log in STATUS.md");
    }

    private async Task WriteAsync(string target, List<string> current)
    {
        await FileLock.WaitAsync();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            List<string> lines = File.Exists(target) ? [.. await File.ReadAllLinesAsync(target)] : [];
            List<string> kept = [.. lines.Where(l => l.StartsWith('[') && BlockOf(l) != _block), .. current];
            var ordered = kept.Select((l, i) => (Line: l, Index: i)).OrderBy(x => Number(BlockOf(x.Line))).ThenBy(x => BlockOf(x.Line), StringComparer.Ordinal)
                .ThenBy(x => x.Index).Select(x => x.Line);
            await File.WriteAllTextAsync(target, Header() + string.Join('\n', ordered) + "\n");
        }
        finally
        {
            FileLock.Release();
        }
    }

    private static string? BlockOf(string line) => LinePattern().Match(line) is { Success: true } m ? m.Groups[1].Value : null;

    private static int Number(string? block) => block is null ? int.MaxValue : int.Parse(NumberPattern().Match(block).Value, System.Globalization.CultureInfo.InvariantCulture);

    private static string Header() =>
        $"# The statements of the probe on Prism AI Workflow (tests/Prism.Agents.PrismWorkflow.Probe) at PrismAI.Workflow {WorkflowVersion}, " +
        $"on Microsoft Agent Framework {typeof(Microsoft.Agents.AI.Workflows.Workflow).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0]} " +
        $"and {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}.\n" +
        "# One block per question P1 to P16 of design 08, section 6. [TRUE ] observed, [FALSE] not observed; a [FALSE] is not a failure.\n" +
        "# PrismWorkflowProbeTests says which value design 08 relies on, and ProbeFindings.md what each answer means.\n";

    [GeneratedRegex(@"^\[(?:TRUE |FALSE)\] (P\d+(?:/[a-z0-9-]+)?): ")]
    private static partial Regex LinePattern();

    [GeneratedRegex(@"\d+")]
    private static partial Regex NumberPattern();

    private static string SourceFolder([CallerFilePath] string here = "") => Path.GetDirectoryName(here)!;
}
