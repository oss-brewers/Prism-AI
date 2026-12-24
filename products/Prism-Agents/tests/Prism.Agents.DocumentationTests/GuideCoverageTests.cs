using System.Text.RegularExpressions;

namespace Prism.Agents.DocumentationTests;

/// <summary>The documentation's parts (DX-2; design 11, section 15; design 13, section 13, release criterion 9): a guide for each area of the
/// requirements' section 7, the pages of the operations guide the release criterion names, and every page reachable from the index.</summary>
[Trait("Category", "Unit")]
public sealed partial class GuideCoverageTests
{
    /// <summary>The guide of each area of the requirements' section 7 (7.18 and 7.19 are what other components provide, not areas of use).</summary>
    internal static IReadOnlyDictionary<string, string> GuideOfArea { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["7.1"] = "guides/defining-agents.md",
        ["7.2"] = "guides/models.md",
        ["7.3"] = "guides/tools.md",
        ["7.4"] = "guides/context-and-memory.md",
        ["7.5"] = "guides/knowledge-with-prism-rag.md",
        ["7.6"] = "guides/multi-agent.md",
        ["7.7"] = "guides/run-hosts.md",
        ["7.8"] = "operations/database.md",
        ["7.9"] = "guides/approvals-and-questions.md",
        ["7.10"] = "security/tenancy.md",
        ["7.11"] = "security/README.md",
        ["7.12"] = "guides/code-execution.md",
        ["7.13"] = "guides/files.md",
        ["7.14"] = "operations/telemetry.md",
        ["7.15"] = "guides/testing-and-evaluation.md",
        ["7.16"] = "extending/README.md",
        ["7.17"] = "operations/deployment.md",
    };

    [Fact]
    public void Each_area_of_the_requirements_has_a_guide()
    {
        var requirements = File.ReadAllText(Path.Combine(Docs.RepositoryRoot, "design", "Prism-Agents", "product", "requirements", "system-requirements.md"));
        var areas = Area().Matches(requirements).Select(m => m.Groups["n"].Value).Where(n => n is not "7.18" and not "7.19").ToList();
        areas.Should().HaveCountGreaterThanOrEqualTo(17, "section 7 of the requirements lists the areas");
        GuideOfArea.Keys.Should().BeEquivalentTo(areas, "each area of section 7 has a guide, and each guide an area");
        foreach (var (area, page) in GuideOfArea)
        {
            File.Exists(Docs.PathOf(page)).Should().BeTrue($"the guide of area {area} is docs/{page}");
        }
    }

    [Theory]
    [InlineData("operations/deployment.md")]
    [InlineData("operations/sandbox-setup.md")]
    [InlineData("operations/backup-and-restore.md")]
    [InlineData("operations/upgrade.md")]
    [InlineData("operations/soc2-mapping.md")]
    public void The_operations_guide_has_the_pages_the_release_criterion_names(string page)
    {
        File.Exists(Docs.PathOf(page)).Should().BeTrue($"the operations guide has docs/{page}");
    }

    [Fact]
    public void Every_page_is_reachable_from_the_index()
    {
        var root = Path.Combine(Docs.AgentsRoot, "docs");
        var pages = Directory.EnumerateFiles(root, "*.md", SearchOption.AllDirectories).Select(p => Path.GetRelativePath(root, p).Replace('\\', '/')).ToHashSet(StringComparer.Ordinal);
        var reached = new HashSet<string>(StringComparer.Ordinal) { "README.md" };
        var queue = new Queue<string>(reached);
        while (queue.TryDequeue(out var page))
        {
            var directory = Path.GetDirectoryName(Path.Combine(root, page))!;
            foreach (Match link in Link().Matches(File.ReadAllText(Path.Combine(root, page))))
            {
                var target = Path.GetRelativePath(root, Path.GetFullPath(Path.Combine(directory, link.Groups["path"].Value))).Replace('\\', '/');
                if (pages.Contains(target) && reached.Add(target))
                {
                    queue.Enqueue(target);
                }
            }
        }

        pages.Except(reached).Should().BeEmpty("every page of docs/ is reached by links from docs/README.md");
    }

    [GeneratedRegex(@"^### (?<n>7\.\d+) ", RegexOptions.Multiline)]
    private static partial Regex Area();

    [GeneratedRegex(@"\]\((?<path>[^)#\s]+\.md)(?:#[^)]*)?\)")]
    private static partial Regex Link();
}
