using System.Text.RegularExpressions;

namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-0.4: the reference table is one data file, build/dependency-rules.json, that document 00 and the tests share.</summary>
[Trait("Category", "Unit")]
public sealed partial class ReferenceTableTests
{
    [Fact]
    public void Every_source_project_has_a_row_and_a_built_assembly_that_this_project_inspects()
    {
        SolutionModel.SourceProjects.Should().NotBeEmpty();
        SolutionModel.SourceProjects.Should().OnlyContain(p => SolutionModel.Table.ContainsKey(p), "build/dependency-rules.json has a row for every source project");
        SolutionModel.Assemblies.Select(a => a.GetName().Name).Should().BeEquivalentTo(SolutionModel.SourceProjects,
            "tests/Prism.Agents.ArchitectureTests references every source project, so that every rule sees it");
    }

    [Fact]
    public void Document_00_names_the_same_projects_as_the_data_file()
    {
        var document = Path.Combine(SolutionModel.Root, "..", "..", "design", "Prism-Agents", "implementation", "00-solution-structure-and-bootstrap.md");
        Assert.SkipUnless(File.Exists(document), "The plan is in the monorepo's design folder, which this copy does not have.");
        var text = File.ReadAllText(document);
        var section = text[text.IndexOf("### 3.1", StringComparison.Ordinal)..text.IndexOf("### 3.2", StringComparison.Ordinal)];
        var rows = ProjectRow().Matches(section).Cast<Match>().ToList();
        rows.Select(m => m.Groups[1].Value).Should().BeEquivalentTo(SolutionModel.Table.Keys, "document 00, section 3.1, shows the rows of build/dependency-rules.json");
        foreach (var match in rows)
        {
            match.Groups[2].Value.Trim().Should().Be(SolutionModel.Table[match.Groups[1].Value].CreatedBy, $"the work package that creates {match.Groups[1].Value}");
        }
    }

    [GeneratedRegex(@"^\| `(Prism\.Agents[\w.]*)`[^|]*\| (WP-\d+\.\d+) \|", RegexOptions.Multiline)]
    private static partial Regex ProjectRow();
}
