using System.Text.RegularExpressions;

namespace PrismRag.ArchitectureTests;

/// <summary>
/// What the carve-out removed stays removed (C3.2, C3.6): no project references Microsoft Agent Framework, Prism-Agents
/// or Prism AI Workflow, and no type of the solution is a canvas type.
/// </summary>
public sealed partial class CarveOutTests
{
    private static readonly Lazy<SourceTree> _tree = new(() => SourceTree.FromDisk(Product.SolutionRoot));

    [Fact]
    public void NoAgentFramework__no_project_references_a_Microsoft_Agents_package__or_Prism_Agents__or_Prism_AI_Workflow()
    {
        var offenders = _tree.Value.Projects
            .SelectMany(project => TargetRules.PackageReferences(_tree.Value, project)
                .Where(package => package.StartsWith("Microsoft.Agents", StringComparison.Ordinal) || package.StartsWith("PrismAI.Agents", StringComparison.Ordinal) || package.StartsWith("PrismAI.Workflow", StringComparison.Ordinal))
                .Select(package => $"{project}: {package}")
                .Concat(TargetRules.ProjectReferences(_tree.Value, project)
                    .Where(reference => reference.Contains("Prism-Agents", StringComparison.OrdinalIgnoreCase) || reference.Contains("Prism-Workflow", StringComparison.OrdinalIgnoreCase) || reference.Contains("Prism.Workflows", StringComparison.Ordinal))
                    .Select(reference => $"{project}: {reference}")))
            .ToList();

        Assert.True(offenders.Count == 0, $"Projects that reference what the carve-out removed:\n  {string.Join("\n  ", offenders)}");
    }

    [Fact]
    public void NoCanvas__no_type_of_the_solution_is_named_Canvas()
    {
        var offenders = _tree.Value.Files
            .Where(file => file.EndsWith(".cs", StringComparison.Ordinal) && !file.StartsWith("tests/PrismRag.ArchitectureTests/", StringComparison.Ordinal))
            .SelectMany(file => CanvasTypeRegex().Matches(_tree.Value.Read(file)).Select(match => $"{file}: {match.Groups["name"].Value}"))
            .ToList();

        Assert.True(offenders.Count == 0, $"Canvas types, which left with the canvas for Prism AI Studio (C3.2):\n  {string.Join("\n  ", offenders)}");
    }

    [Fact]
    public void Seeded__a_canvas_type_and_an_agent_framework_reference__are_found()
    {
        var tree = SourceTree.InMemory(new Dictionary<string, string>
        {
            ["src/A/A.csproj"] = """<Project><ItemGroup><PackageReference Include="Microsoft.Agents.AI.Workflows" /></ItemGroup></Project>""",
            ["src/A/Canvas.cs"] = "namespace A; public sealed record CanvasDocument(string Id);",
        });

        TargetRules.PackageReferences(tree, "src/A/A.csproj").Should().Contain("Microsoft.Agents.AI.Workflows");
        CanvasTypeRegex().Matches(tree.Read("src/A/Canvas.cs")).Select(match => match.Groups["name"].Value).Should().Equal("CanvasDocument");
    }

    [GeneratedRegex(@"\b(?:class|record|struct|interface|enum)\s+(?<name>Canvas\w*)\b")]
    private static partial Regex CanvasTypeRegex();
}
