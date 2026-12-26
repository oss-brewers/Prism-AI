using System.Text.RegularExpressions;

namespace PrismRag.ArchitectureTests;

/// <summary>Every packable project has a package identifier under the suite's prefix PrismAI.RAG (work package C0.7).</summary>
public sealed partial class PackageIdTests
{
    [Fact]
    public void Every_packable_project__has_an_identifier_under_PrismAI_RAG()
    {
        var violations = new List<string>();
        foreach (var project in Directory.EnumerateFiles(Path.Combine(Product.SolutionRoot, "src"), "*.csproj", SearchOption.AllDirectories))
        {
            var text = File.ReadAllText(project);
            if (!PackableRegex().IsMatch(text))
            {
                continue;
            }

            var id = PackageIdRegex().Match(text);
            if (!id.Success || !id.Groups["id"].Value.StartsWith("PrismAI.RAG", StringComparison.Ordinal))
            {
                violations.Add($"{Path.GetFileName(project)}: {(id.Success ? id.Groups["id"].Value : "no PackageId")}");
            }
        }

        Assert.True(violations.Count == 0, string.Join("\n", violations));
    }

    [Fact]
    public void The_command_line_tool__is_named_prism_rag()
    {
        var cli = File.ReadAllText(Path.Combine(Product.SolutionRoot, "src", "Hosts", "PrismRag.Cli", "PrismRag.Cli.csproj"));

        Assert.Contains("<ToolCommandName>prism-rag</ToolCommandName>", cli, StringComparison.Ordinal);
    }

    [GeneratedRegex("<IsPackable>\\s*true\\s*</IsPackable>")]
    private static partial Regex PackableRegex();

    [GeneratedRegex("<PackageId>(?<id>[^<]+)</PackageId>")]
    private static partial Regex PackageIdRegex();
}
