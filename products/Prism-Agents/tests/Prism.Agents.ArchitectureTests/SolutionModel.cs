using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Prism.Agents.ArchitectureTests;

/// <summary>One row of the reference table: what a source project may reference.</summary>
public sealed record ProjectRule(string Name, string CreatedBy, IReadOnlyList<string> Projects, IReadOnlyList<string> Packages);

/// <summary>The references a project file declares, analyzers left out.</summary>
public sealed record DeclaredReferences(string Project, IReadOnlyList<string> Projects, IReadOnlyList<string> Packages);

/// <summary>The solution as data (WP-0.4): the source projects, their built assemblies, the references they declare, and the reference table
/// of document 00, section 3.1, read from build/dependency-rules.json.</summary>
public static partial class SolutionModel
{
    private static readonly Lazy<JsonDocument> Rules = new(() => JsonDocument.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "dependency-rules.json"))));

    /// <summary>The folder of Prism.Agents.slnx.</summary>
    public static string Root { get; } = FindRoot();

    /// <summary>The source projects: every folder under src with a project of its name.</summary>
    public static IReadOnlyList<string> SourceProjects { get; } = Directory.GetDirectories(Path.Combine(Root, "src"))
        .Where(d => File.Exists(Path.Combine(d, Path.GetFileName(d) + ".csproj"))).Select(Path.GetFileName).OfType<string>().Order(StringComparer.Ordinal).ToList();

    /// <summary>The reference table, by project.</summary>
    public static IReadOnlyDictionary<string, ProjectRule> Table { get; } = Rules.Value.RootElement.GetProperty("projects").EnumerateObject()
        .ToDictionary(p => p.Name, p => new ProjectRule(p.Name, p.Value.GetProperty("createdBy").GetString()!,
            [.. p.Value.GetProperty("projects").EnumerateArray().Select(e => e.GetString()!)],
            [.. p.Value.GetProperty("packages").EnumerateArray().Select(e => e.GetString()!)]), StringComparer.Ordinal);

    /// <summary>The two core projects.</summary>
    public static IReadOnlyList<string> Core { get; } = [.. Rules.Value.RootElement.GetProperty("core").EnumerateArray().Select(e => e.GetString()!)];

    /// <summary>Packages no source project may reference: model providers' SDKs and tokenizers.</summary>
    public static IReadOnlyList<string> ForbiddenPackages { get; } = [.. Rules.Value.RootElement.GetProperty("forbiddenPackages").GetProperty("patterns").EnumerateArray().Select(e => e.GetString()!)];

    /// <summary>Packages only one project may reference.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> OnlyIn { get; } = Rules.Value.RootElement.GetProperty("onlyIn").EnumerateObject()
        .ToDictionary(p => p.Name, p => (IReadOnlyList<string>)[.. p.Value.EnumerateArray().Select(e => e.GetString()!)], StringComparer.Ordinal);

    /// <summary>The built assembly of every source project, loaded through this test project's references.</summary>
    public static IReadOnlyList<Assembly> Assemblies { get; } = [.. SourceProjects.Where(p => File.Exists(Path.Combine(AppContext.BaseDirectory, p + ".dll"))).Select(p => Assembly.Load(p))];

    /// <summary>The references a source project's file declares.</summary>
    public static DeclaredReferences Declared(string project)
    {
        var document = XDocument.Load(Path.Combine(Root, "src", project, project + ".csproj"));
        var projects = document.Descendants("ProjectReference").Select(e => Path.GetFileNameWithoutExtension(e.Attribute("Include")!.Value.Replace('\\', '/'))).ToList();
        // A reference with no assets brings nothing into the project; the command-line tool uses such references to leave packages out of its
        // graph (WP-9.7), so they are not dependencies.
        var packages = document.Descendants("PackageReference")
            .Where(e => !string.Equals(e.Attribute("ExcludeAssets")?.Value, "all", StringComparison.OrdinalIgnoreCase))
            .SelectMany(e => e.Attribute("Include")!.Value.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Where(p => !IsAnalyzer(p)).ToList();
        return new DeclaredReferences(project, projects, packages);
    }

    /// <summary>The packages a source project resolved, with their versions, from its restore output.</summary>
    public static IReadOnlyList<(string Id, string Version)> Resolved(string project)
    {
        var assets = Path.Combine(Root, "src", project, "obj", "project.assets.json");
        using var json = JsonDocument.Parse(File.ReadAllText(assets));
        return [.. json.RootElement.GetProperty("libraries").EnumerateObject()
            .Where(l => l.Value.GetProperty("type").GetString() == "package")
            .Select(l => (Id: l.Name.Split('/')[0], Version: l.Name.Split('/')[1]))];
    }

    /// <summary>The C# files of a source project, without build output.</summary>
    public static IEnumerable<string> SourceFiles(string project) =>
        Directory.EnumerateFiles(Path.Combine(Root, "src", project), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    /// <summary>Whether a package matches a pattern: equal, or a prefix when the pattern ends in '*', or a '*' segment between dots.</summary>
    public static bool Matches(string package, string pattern) =>
        Regex.IsMatch(package, "^" + Regex.Escape(pattern).Replace("\\*", ".*", StringComparison.Ordinal) + "$", RegexOptions.IgnoreCase);

    private static bool IsAnalyzer(string package) => package.StartsWith("Microsoft.CodeAnalysis.", StringComparison.Ordinal) && package.EndsWith("Analyzers", StringComparison.Ordinal);

    private static string FindRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "Prism.Agents.slnx")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName ?? throw new InvalidOperationException("The solution root (Prism.Agents.slnx) was not found.");
    }
}
