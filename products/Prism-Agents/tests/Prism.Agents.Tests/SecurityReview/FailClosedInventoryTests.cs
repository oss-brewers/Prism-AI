using System.Reflection;
using System.Text.RegularExpressions;

namespace Prism.Agents.Tests.SecurityReview;

/// <summary>WP-9.4, the plan's <c>FailClosedTests</c> as a committed table (design 13, section 8; design 09, section 10; SEC-9): the inventory
/// (<c>products/Prism-Agents/docs/security/fail-closed-inventory.md</c>) is read, every row of design 09's table of checks has a row in it, and every
/// test a row names is a test of this project; a check added to the design with no row, or a row whose test was renamed or removed, fails the
/// build. A cell that says <c>n/a:</c> gives the reason a check cannot fail that way. The cases of each check are in the classes the rows
/// name.</summary>
[Trait("Category", "Security")]
public sealed partial class FailClosedInventoryTests
{
    [Fact]
    public void Every_check_of_the_design_has_a_row_of_the_inventory()
    {
        var checks = DesignChecks();
        var rows = Inventory();

        checks.Should().HaveCountGreaterThanOrEqualTo(9, "design 09, section 10 lists the checks of the runtime");
        checks.Except(rows.Select(r => r.DesignRow), StringComparer.Ordinal).Should().BeEmpty("a check of design 09, section 10 has a row of the inventory");
        rows.Select(r => r.DesignRow).Where(d => d != "—").Except(checks, StringComparer.Ordinal).Should().BeEmpty("a row names a check of the design, as the design words it");
    }

    [Fact]
    public void Every_row_has_both_tests_and_each_is_a_test_of_this_project()
    {
        var tests = TestMethods();

        foreach (var row in Inventory())
        {
            Check(row.Throws, $"row {row.Number} ({row.Check}) names its test of a check that throws");
            Check(row.TimesOut, $"row {row.Number} ({row.Check}) names its test of a check that does not answer in time");
            (row.Throws.StartsWith("n/a:", StringComparison.Ordinal) && row.TimesOut.StartsWith("n/a:", StringComparison.Ordinal)).Should().BeFalse(
                $"row {row.Number} ({row.Check}) has at least one test");
        }

        // A cell is a test of this project, or "n/a:" and why the check cannot fail that way.
        void Check(string cell, string because)
        {
            if (cell.StartsWith("n/a:", StringComparison.Ordinal))
            {
                cell.Length.Should().BeGreaterThan("n/a: ".Length + 10, because + ", or says why there is none");
            }
            else
            {
                tests.Should().Contain(cell, because);
            }
        }
    }

    internal sealed record Row(int Number, string Check, string DesignRow, string Throws, string TimesOut);

    internal static IReadOnlyList<Row> Inventory()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "products", "Prism-Agents", "docs", "security", "fail-closed-inventory.md")).ReplaceLineEndings("\n");
        var rows = InventoryRow().Matches(text).Select(m => new Row(int.Parse(m.Groups["n"].Value, System.Globalization.CultureInfo.InvariantCulture), m.Groups["check"].Value.Trim(),
            m.Groups["design"].Value.Trim(), Unquote(m.Groups["throws"].Value), Unquote(m.Groups["times"].Value))).ToList();
        rows.Should().NotBeEmpty("the inventory has rows");
        return rows;
    }

    // The checks of design 09, section 10: the first column of its table, from the heading to the next.
    private static List<string> DesignChecks()
    {
        var text = File.ReadAllText(Path.Combine(RepositoryRoot(), "design", "Prism-Agents", "design", "09-tenancy-security-and-audit.md")).ReplaceLineEndings("\n");
        var start = text.IndexOf("## 10. Failing closed", StringComparison.Ordinal);
        start.Should().BeGreaterThanOrEqualTo(0, "design 09 has its section 10");
        var end = text.IndexOf("\n## ", start + 1, StringComparison.Ordinal);
        var section = text[start..(end < 0 ? text.Length : end)];
        return [.. DesignRow().Matches(section).Select(m => m.Groups["check"].Value.Trim()).Where(c => c is not "Check" && !c.StartsWith("---", StringComparison.Ordinal))];
    }

    // Every test method of this assembly, as Class.Method; a nested class is named by itself.
    private static HashSet<string> TestMethods() =>
    [
        .. typeof(FailClosedInventoryTests).Assembly.GetTypes()
            .SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(m => m.GetCustomAttribute<FactAttribute>(inherit: true) is not null)
                .Select(m => $"{t.Name}.{m.Name}")),
    ];

    private static string Unquote(string cell)
    {
        var trimmed = cell.Trim();
        return trimmed.StartsWith('`') && trimmed.IndexOf('`', 1) == trimmed.Length - 1 ? trimmed[1..^1] : trimmed;
    }

    private static string RepositoryRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "design", "Prism-Agents")) && Directory.Exists(Path.Combine(directory.FullName, "products", "Prism-Agents", "docs")))
            {
                return directory.FullName;
            }
        }

        throw new DirectoryNotFoundException("The repository's design and documentation folders were not found above the test's directory.");
    }

    [GeneratedRegex(@"^\| (?<n>\d+) \| (?<check>[^|]+)\| (?<design>[^|]+)\| [^|]+\| (?<throws>[^|]+)\| (?<times>[^|]+)\|$", RegexOptions.Multiline)]
    private static partial Regex InventoryRow();

    [GeneratedRegex(@"^\| (?<check>[^|]+)\| [^|]+\|$", RegexOptions.Multiline)]
    private static partial Regex DesignRow();
}
