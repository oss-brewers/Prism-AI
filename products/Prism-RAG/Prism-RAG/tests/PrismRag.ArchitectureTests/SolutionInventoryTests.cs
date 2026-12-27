using System.Text.RegularExpressions;

namespace PrismRag.ArchitectureTests;

/// <summary>
/// The solution holds exactly the projects of the design (RAG-ORG-1; C3.7): those of <c>SolutionInventory.txt</c>, the
/// committed list of design 01, section 2, as it stands after phase C3. A package that adds or removes a project changes
/// the list in the same commit.
/// </summary>
[Trait("Category", "Unit")]
public sealed partial class SolutionInventoryTests
{
    [Fact]
    public void The_solution__holds_exactly_the_projects_of_the_committed_inventory()
    {
        var solution = ProjectPattern().Matches(File.ReadAllText(Path.Combine(Product.SolutionRoot, "PrismRag.slnx")))
            .Select(match => match.Groups["path"].Value).Order(StringComparer.Ordinal).ToList();
        var inventory = File.ReadAllLines(Path.Combine(Product.SolutionRoot, "tests", "PrismRag.ArchitectureTests", "SolutionInventory.txt"))
            .Where(line => line.Length > 0 && !line.StartsWith('#', StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();

        solution.Except(inventory, StringComparer.Ordinal).Should().BeEmpty("a project the design does not list is not in the solution");
        inventory.Except(solution, StringComparer.Ordinal).Should().BeEmpty("a project the design lists is in the solution");
    }

    [Fact]
    public void No_project_of_what_left__is_in_the_inventory()
    {
        var inventory = File.ReadAllLines(Path.Combine(Product.SolutionRoot, "tests", "PrismRag.ArchitectureTests", "SolutionInventory.txt"));

        inventory.Should().NotContain(line => line.Contains("/Modules/Identity/", StringComparison.Ordinal) || line.Contains("/Modules/Models/", StringComparison.Ordinal)
            || line.Contains("/Modules/Agents/", StringComparison.Ordinal) || line.Contains("/Modules/Conversations/", StringComparison.Ordinal)
            || line.Contains("/Modules/Channels/", StringComparison.Ordinal) || line.Contains("PrismRag.AI", StringComparison.Ordinal)
            || line.Contains("/Web/prismrag-web", StringComparison.Ordinal));
    }

    [GeneratedRegex("<Project Path=\"(?<path>[^\"]+)\"")]
    private static partial Regex ProjectPattern();
}
