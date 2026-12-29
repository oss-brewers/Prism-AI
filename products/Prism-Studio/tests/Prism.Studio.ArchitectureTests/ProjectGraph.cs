using System.Xml.Linq;

namespace Prism.Studio.ArchitectureTests;

/// <summary>A project of the solution as its project file declares it: its name, where it is, and what it references.</summary>
public sealed record ProjectNode(string Name, string Folder, IReadOnlyList<string> Projects, IReadOnlyList<string> Packages)
{
    public bool IsSource => Folder.StartsWith("src/", StringComparison.Ordinal);
    public bool IsHost => Folder.StartsWith("hosts/", StringComparison.Ordinal);
    public bool IsTest => Folder.StartsWith("tests/", StringComparison.Ordinal);
}

/// <summary>The projects of src/ and hosts/ (tests are out of the rules), read from their project files.</summary>
public sealed class ProjectGraph(IReadOnlyList<ProjectNode> projects)
{
    public IReadOnlyList<ProjectNode> Projects { get; } = projects;

    public ProjectNode? Find(string name) => Projects.FirstOrDefault(p => p.Name == name);

    public static string ProductRoot { get; } = FindRoot();

    public static ProjectGraph Load()
    {
        var nodes = new List<ProjectNode>();
        foreach (var top in new[] { "src", "hosts" })
        {
            var folder = Path.Combine(ProductRoot, top);
            if (!Directory.Exists(folder))
            {
                continue;
            }

            foreach (var file in Directory.EnumerateFiles(folder, "*.csproj", SearchOption.AllDirectories))
            {
                var document = XDocument.Load(file);
                if (document.Descendants("PrismStudioReceiving").Any(e => e.Value.Trim() == "true"))
                {
                    continue; // out of the build until its receiving package turns it on (document 00, section 6)
                }

                var projects = document.Descendants("ProjectReference")
                    .Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value.Replace('\\', '/')))
                    .ToList();
                var packages = document.Descendants("PackageReference")
                    .Where(e => e.Attribute("PrivateAssets")?.Value != "all")
                    .Select(e => e.Attribute("Include")!.Value)
                    .ToList();
                var relative = Path.GetRelativePath(ProductRoot, Path.GetDirectoryName(file)!).Replace('\\', '/') + "/";
                nodes.Add(new ProjectNode(Path.GetFileNameWithoutExtension(file), relative, projects, packages));
            }
        }

        return new ProjectGraph(nodes);
    }

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Prism.Studio.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("Prism.Studio.slnx was not found above the test's folder.");
    }
}
