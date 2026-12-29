using System.Text.RegularExpressions;

namespace Prism.Studio.ArchitectureTests;

/// <summary>T12.5: every quality requirement of the requirements (section 9, and the platform requirements the package names, STU-PLT-1 and
/// STU-PLT-4) has a record in <c>design/Prism-Studio/implementation/records/t12.5-requirement-suites.md</c>: a row naming the suite that proves it,
/// what it measured, and its state; and every suite a row names exists in the tests or the browser journeys. The records are the repository's,
/// beside the plan: the test reads them from the monorepo, as the web client's contract tests read design 08.</summary>
public sealed partial class QualityRecordTests
{
    private static readonly string Repository = Path.GetFullPath(Path.Combine(ProjectGraph.ProductRoot, "..", ".."));

    private static string Record => Path.Combine(Repository, "design", "Prism-Studio", "implementation", "records", "t12.5-requirement-suites.md");

    /// <summary>The quality requirements: the rows of section 9 of the requirements, and the two platform requirements T12.5 proves.</summary>
    internal static IReadOnlyList<string> QualityRequirements()
    {
        var text = File.ReadAllText(Path.Combine(Repository, "design", "Prism-Studio", "product", "requirements", "system-requirements.md"));
        var start = text.IndexOf("## 9. Quality requirements", StringComparison.Ordinal);
        var end = text.IndexOf("## 10.", start, StringComparison.Ordinal);
        start.Should().BeGreaterThan(0, "the requirements have a section 9 of quality requirements");
        return [.. Row().Matches(text[start..end]).Select(m => m.Groups[1].Value), "STU-PLT-1", "STU-PLT-4"];
    }

    /// <summary>The record's rows: requirement, suites, verified by, measured, state.</summary>
    private static Dictionary<string, string[]> Rows() =>
        File.ReadAllLines(Record).Select(l => l.Trim()).Where(l => Row().IsMatch(l))
            .Select(l => l.Trim('|').Split('|').Select(c => c.Trim()).ToArray())
            .ToDictionary(c => c[0], c => c, StringComparer.Ordinal);

    [Fact]
    public void Every_quality_requirement_has_a_record_with_its_suite_its_number_and_its_state()
    {
        var rows = Rows();
        var missing = QualityRequirements().Where(r => !rows.ContainsKey(r)).ToList();
        missing.Should().BeEmpty("each quality requirement has a row in the record");
        foreach (var (requirement, cells) in rows)
        {
            cells.Should().HaveCount(5, $"{requirement}: requirement, suites, verified by, measured, state");
            cells[1].Should().NotBeNullOrWhiteSpace($"{requirement} names its suite");
            cells[3].Should().NotBeNullOrWhiteSpace($"{requirement} says what was measured, or why nothing is");
            cells[4].Should().MatchRegex("^(Met|Met on this machine|Not met|Waits for people|Partly met)", $"{requirement} has a state");
        }
    }

    [Fact]
    public void Every_suite_a_record_names_exists()
    {
        var sources = Directory.EnumerateFiles(Path.Combine(ProjectGraph.ProductRoot, "tests"), "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(ProjectGraph.ProductRoot, "src", "Web", "e2e"), "*.ts"))
            .Concat(Directory.EnumerateFiles(Path.Combine(ProjectGraph.ProductRoot, "src", "Web", "src"), "*.test.ts*", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                        && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Name: Path.GetFileName(f), Text: File.ReadAllText(f)))
            .ToList();
        var unknown = new List<string>();
        foreach (var (requirement, cells) in Rows())
        {
            foreach (Match name in Suite().Matches(cells[1]))
            {
                var suite = name.Groups[1].Value;
                if (!sources.Any(s => s.Name.StartsWith(suite + ".", StringComparison.Ordinal) || s.Text.Contains($"class {suite}", StringComparison.Ordinal)
                                      || s.Text.Contains($"// {suite} ", StringComparison.Ordinal)))
                {
                    unknown.Add($"{requirement}: {suite}");
                }
            }
        }

        unknown.Should().BeEmpty("a record names suites that exist");
    }

    [GeneratedRegex(@"^\| (STU-[A-Z]+-\d+) \|", RegexOptions.Multiline)]
    private static partial Regex Row();

    // A suite as the record names it: in backticks, a class or a journey's name.
    [GeneratedRegex(@"`([A-Za-z][A-Za-z0-9]+)`")]
    private static partial Regex Suite();
}
