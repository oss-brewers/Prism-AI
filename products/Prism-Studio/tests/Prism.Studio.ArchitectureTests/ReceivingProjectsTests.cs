using System.Xml.Linq;

namespace Prism.Studio.ArchitectureTests;

/// <summary>T0.5: every folder that Prism-RAG's carve-out (its phase C3) names as a destination exists, says what it receives, which Prism-RAG
/// work package moves it and which Studio work package adapts it, and is in the solution.</summary>
public sealed class ReceivingProjectsTests
{
    /// <summary>The destinations of Prism-RAG's work packages C3.2 to C3.5, with the work package that moves into each. The web client is Studio's
    /// own (owner's decision, 2026-12-25; phase T13): <c>src/Web</c> receives nothing.</summary>
    public static TheoryData<string, string> Destinations => new()
    {
        { "src/Canvas/Prism.Studio.Canvas", "C3.2" },
        { "src/Runtime/Prism.Studio.Nodes", "C3.2" },
        { "src/Modules/Design/Prism.Studio.Design", "C3.3" },
        { "src/Modules/Apps/Prism.Studio.Apps", "C3.3" },
        { "src/Modules/Channels/Prism.Studio.Channels", "C3.3" },
        { "src/Modules/Catalogue/Prism.Studio.Catalogue", "C3.3" },
        { "src/Plugins/Channels", "C3.3" },
        { "src/Plugins/Tools", "C3.3" },
        { "src/Modules/Identity/Prism.Studio.Identity", "C3.4" },
        { "src/Modules/Operate/Prism.Studio.Operate", "C3.5" },
    };

    [Theory]
    [MemberData(nameof(Destinations))]
    public void A_destination_exists_and_says_what_it_receives(string folder, string ragWorkPackage)
    {
        var path = Path.Combine(ProjectGraph.ProductRoot, folder);
        Directory.Exists(path).Should().BeTrue($"Prism-RAG's {ragWorkPackage} moves code into {folder}");
        var receiving = Path.Combine(path, "RECEIVING.md");
        if (!File.Exists(receiving))
        {
            // A project whose adapting package has switched it on keeps RECEIVING.md until the move has been received; after that the
            // package records the reception in STATUS and may delete the file. A live project with a Received folder still has it.
            Directory.EnumerateFiles(path, "*.csproj").Should().NotBeEmpty($"{folder} is a project once its receiving package has run");
            return;
        }

        var text = File.ReadAllText(receiving);
        text.Should().Contain($"Prism-RAG's work package {ragWorkPackage}").And.MatchRegex(@"Studio's work package T\d+\.\d+");
    }

    [Fact]
    public void Every_receiving_project_is_in_the_solution()
    {
        var solution = XDocument.Load(Path.Combine(ProjectGraph.ProductRoot, "Prism.Studio.slnx"));
        var listed = solution.Descendants("Project").Select(p => p.Attribute("Path")!.Value.Replace('\\', '/')).ToHashSet();
        var receiving = Directory.EnumerateFiles(ProjectGraph.ProductRoot, "*.csproj", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => Path.GetRelativePath(ProjectGraph.ProductRoot, f).Replace('\\', '/'))
            .ToList();
        receiving.Should().NotBeEmpty();
        receiving.Should().OnlyContain(p => listed.Contains(p), "every project of the product is in Prism.Studio.slnx, so that it builds");
    }

    [Fact]
    public void No_live_project_references_a_receiving_project()
    {
        // A receiving project compiles nothing until its adapting package switches it on (Directory.Build.targets), so nothing may depend on it.
        var all = Directory.EnumerateFiles(ProjectGraph.ProductRoot, "*.csproj", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Select(f => (Name: Path.GetFileNameWithoutExtension(f), Document: XDocument.Load(f)))
            .ToList();
        var receiving = all.Where(p => p.Document.Descendants("PrismStudioReceiving").Any(e => e.Value.Trim() == "true")).Select(p => p.Name).ToHashSet();
        receiving.Should().NotBeEmpty();
        var offenders = from p in all
                        where !receiving.Contains(p.Name)
                        from r in p.Document.Descendants("ProjectReference")
                        let target = Path.GetFileNameWithoutExtension(r.Attribute("Include")!.Value.Replace('\\', '/'))
                        where receiving.Contains(target)
                        select $"{p.Name} references the receiving project {target}";
        offenders.Should().BeEmpty();
    }
}
