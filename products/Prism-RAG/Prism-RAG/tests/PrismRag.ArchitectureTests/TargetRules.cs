using System.Text.Json;
using System.Text.RegularExpressions;

namespace PrismRag.ArchitectureTests;

/// <summary>
/// The target rules of the context layer (design/Prism-RAG/implementation/00-baseline-and-bootstrap.md, section 7).
/// Each rule is checked against the source tree, with a committed list of the violations known when it was written
/// (TargetRules.Known.json). A package that removes a violation shortens the list in the same change; no package may
/// lengthen it. A rule whose list is empty is absolute.
/// </summary>
internal static partial class TargetRules
{
    public const string KnownFileName = "TargetRules.Known.json";

    /// <summary>The modules that make up the knowledge side (they stay).</summary>
    public static readonly IReadOnlyList<string> KnowledgeModules = ["Knowledge", "Templates", "Ingestion", "Compilation", "Retrieval", "Memory", "Connectors", "Access"];

    /// <summary>Plugin folders that leave the solution; every other plugin folder is kept.</summary>
    public static readonly IReadOnlyList<string> LeavingPluginFolders = ["Models", "Nodes", "Channels", "Sandbox", "WorkflowHost", "Tools"];

    /// <summary>The provider SDK packages a model client is constructed from.</summary>
    public static readonly IReadOnlyList<string> ProviderClientPackages =
        ["OpenAI", "Azure.AI.OpenAI", "Anthropic", "Anthropic.SDK", "AWSSDK.BedrockRuntime", "Google.GenAI", "Google.Cloud.AIPlatform.V1", "Mscc.GenerativeAI", "OllamaSharp", "Microsoft.Extensions.AI.OpenAI", "Microsoft.Extensions.AI.Ollama"];

    /// <summary>The projects of design 01, section 2, and their tests: what the solution holds when the carve-out is done (C3.7).</summary>
    public static readonly IReadOnlyList<string> LeavingProjectPrefixes =
    [
        "src/Modules/Agents/", "src/Modules/Conversations/", "src/Modules/Channels/", "src/Modules/Identity/", "src/Modules/Models/",
        "src/Plugins/Models/", "src/Plugins/Nodes/", "src/Plugins/Channels/", "src/Plugins/Sandbox/", "src/Plugins/WorkflowHost/", "src/Plugins/Tools/",
        "src/Adapters/", "src/BuildingBlocks/PrismRag.AI/", "src/BuildingBlocks/PrismRag.Abstractions.Agents/", "src/BuildingBlocks/PrismRag.Infrastructure.Migrations.MySql/",
        "src/Hosts/PrismRag.SandboxExecutor/", "src/Hosts/PrismRag.AppHost/",
        "tests/PrismRag.AI.Tests/", "tests/PrismRag.Adapters.Tests/", "tests/PrismRag.Agents.Tests/", "tests/PrismRag.Channels.Tests/", "tests/PrismRag.Conversations.Tests/",
        "tests/PrismRag.Identity.Tests/", "tests/PrismRag.Models.Tests/", "tests/PrismRag.Plugins.Models.", "tests/PrismRag.Plugins.Nodes.Tests/", "tests/PrismRag.Plugins.Channels.Tests/",
        "tests/PrismRag.Plugins.Sandbox.Tests/", "tests/PrismRag.Plugins.WorkflowHost.", "tests/PrismRag.Plugins.Tools.Tests/", "tests/PrismRag.SandboxExecutor.Tests/",
        "tests/PrismRag.FrameworkProbe/", "tests/PrismRag.UI.E2E/",
    ];

    public sealed record Rule(string Id, string Description, string EmptyAfter, Func<SourceTree, IEnumerable<string>> Find);

    public static IReadOnlyList<Rule> All { get; } =
    [
        new("no-ai-reference", "No knowledge module or kept plugin references PrismRag.AI", "C1.6",
            tree => KeptProjects(tree).Where(p => References(tree, p, "PrismRag.AI.csproj")).Select(p => p)),
        new("no-agent-abstractions", "No knowledge module references PrismRag.Abstractions.Agents", "C1.8",
            tree => KnowledgeProjects(tree).Where(p => References(tree, p, "PrismRag.Abstractions.Agents.csproj"))),
        new("no-leaving-contracts", "No knowledge module or kept plugin uses the Identity, Models or Platform contracts", "C1.3",
            tree => KeptProjects(tree)
                .SelectMany(p => tree.SourceFilesOf(p))
                .Where(f => LeavingContractUsing().IsMatch(tree.Read(f)))),
        new("infrastructure-alone", "PrismRag.Infrastructure references no module's contracts", "C1.3",
            tree => tree.Projects
                .Where(p => p.StartsWith("src/BuildingBlocks/PrismRag.Infrastructure/", StringComparison.Ordinal))
                .SelectMany(p => ProjectReferences(tree, p).Where(r => r.Contains("/Modules/", StringComparison.Ordinal) || r.Contains("..\\Modules\\", StringComparison.Ordinal)).Select(r => $"{p} -> {Path.GetFileName(r)}"))),
        new("no-provider-client", "No project constructs a provider's model client", "C2.3",
            // Source projects only: the API and end-to-end tests drive Prism-RAG's own OpenAI-compatible routes with the
            // OpenAI client, which is a client of Prism-RAG, not of a provider.
            tree => tree.Projects.Where(p => p.StartsWith("src/", StringComparison.Ordinal) && PackageReferences(tree, p).Any(ProviderClientPackages.Contains))),
        new("no-agent-framework", "No project references a Microsoft Agent Framework package", "C3.6",
            tree => tree.Projects.Where(p => PackageReferences(tree, p).Any(r => r.StartsWith("Microsoft.Agents.", StringComparison.Ordinal)))),
        new("solution-equals-design", "The solution holds exactly the projects of design 01, section 2", "C3.7",
            tree => tree.Projects.Where(p => LeavingProjectPrefixes.Any(prefix => p.StartsWith(prefix, StringComparison.Ordinal)))),
        new("tenant-column", "Every tenant-owned table has tenant_id (and forced row-level security)", "C7.1",
            tree => WorkspaceOwnedTables(tree)),
    ];

    public static IEnumerable<string> KnowledgeProjects(SourceTree tree) =>
        tree.Projects.Where(p => KnowledgeModules.Any(m => p.StartsWith($"src/Modules/{m}/", StringComparison.Ordinal)));

    public static IEnumerable<string> KeptProjects(SourceTree tree) =>
        KnowledgeProjects(tree).Concat(tree.Projects.Where(p =>
            p.StartsWith("src/Plugins/", StringComparison.Ordinal) &&
            !LeavingPluginFolders.Any(f => p.StartsWith($"src/Plugins/{f}/", StringComparison.Ordinal))));

    public static bool References(SourceTree tree, string project, string referencedFile) =>
        ProjectReferences(tree, project).Any(r => r.Replace('\\', '/').EndsWith("/" + referencedFile, StringComparison.Ordinal));

    public static IEnumerable<string> ProjectReferences(SourceTree tree, string project) =>
        ProjectReferenceRegex().Matches(tree.Read(project)).Select(m => m.Groups["path"].Value);

    public static IEnumerable<string> PackageReferences(SourceTree tree, string project) =>
        PackageReferenceRegex().Matches(tree.Read(project)).Select(m => m.Groups["id"].Value);

    /// <summary>Tables of the PostgreSQL model snapshots (one per module's context) that still carry the workspace column.</summary>
    public static IEnumerable<string> WorkspaceOwnedTables(SourceTree tree)
    {
        var snapshots = tree.Files.Where(f => f.StartsWith("src/BuildingBlocks/PrismRag.Infrastructure.Migrations.Postgres/", StringComparison.Ordinal) && f.EndsWith("ModelSnapshot.cs", StringComparison.Ordinal));
        foreach (var snapshot in snapshots)
        {
            // Each entity block of a snapshot starts with modelBuilder.Entity("…", b => and ends with its ToTable call.
            foreach (var block in tree.Read(snapshot).Split("modelBuilder.Entity(\"", StringSplitOptions.None).Skip(1))
            {
                var table = ToTableRegex().Match(block);
                if (table.Success && block.Contains("\"workspace_id\"", StringComparison.Ordinal))
                {
                    yield return table.Groups["table"].Value;
                }
            }
        }
    }

    public static IReadOnlyDictionary<string, IReadOnlyList<string>> ReadKnown(string path)
    {
        using var stream = File.OpenRead(path);
        var document = JsonSerializer.Deserialize<Dictionary<string, List<string>>>(stream) ?? [];
        return document.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value, StringComparer.Ordinal);
    }

    public static string WriteKnown(SourceTree tree) =>
        JsonSerializer.Serialize(
            All.ToDictionary(rule => rule.Id, rule => rule.Find(tree).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList()),
            _indented);

    private static readonly JsonSerializerOptions _indented = new() { WriteIndented = true };

    /// <summary>The differences between a rule's findings and its list: new violations, and entries that no longer violate.</summary>
    public static (IReadOnlyList<string> Added, IReadOnlyList<string> Stale) Compare(IEnumerable<string> found, IReadOnlyList<string> known)
    {
        var actual = found.ToHashSet(StringComparer.Ordinal);
        return ([.. actual.Except(known, StringComparer.Ordinal).Order(StringComparer.Ordinal)],
                [.. known.Except(actual, StringComparer.Ordinal).Order(StringComparer.Ordinal)]);
    }

    [GeneratedRegex("<ProjectReference\\s+Include=\"(?<path>[^\"]+)\"")]
    private static partial Regex ProjectReferenceRegex();

    [GeneratedRegex("<PackageReference\\s+Include=\"(?<id>[^\"]+)\"")]
    private static partial Regex PackageReferenceRegex();

    [GeneratedRegex(@"(?m)^\s*(global\s+)?using\s+(static\s+)?PrismRag\.(Identity|Models|Platform)\.Contracts(\.[\w.]+)?\s*;")]
    private static partial Regex LeavingContractUsing();

    [GeneratedRegex("ToTable\\(\"(?<table>[^\"]+)\"")]
    private static partial Regex ToTableRegex();
}

/// <summary>A view of the solution's files, relative to the solution root with forward slashes.</summary>
internal sealed class SourceTree
{
    private readonly Func<string, string> _read;
    private readonly Dictionary<string, string> _cache = new(StringComparer.Ordinal);

    public SourceTree(IReadOnlyList<string> files, Func<string, string> read)
    {
        Files = files;
        _read = read;
        Projects = [.. files.Where(f => f.EndsWith(".csproj", StringComparison.Ordinal))];
    }

    public IReadOnlyList<string> Files { get; }

    public IReadOnlyList<string> Projects { get; }

    public string Read(string file)
    {
        if (!_cache.TryGetValue(file, out var text))
        {
            text = _read(file);
            _cache[file] = text;
        }

        return text;
    }

    public IEnumerable<string> SourceFilesOf(string project)
    {
        var folder = project[..(project.LastIndexOf('/', StringComparison.Ordinal) + 1)];
        return Files.Where(f => f.StartsWith(folder, StringComparison.Ordinal) && f.EndsWith(".cs", StringComparison.Ordinal) && !f.Contains("/obj/", StringComparison.Ordinal) && !f.Contains("/bin/", StringComparison.Ordinal));
    }

    public static SourceTree FromDisk(string root)
    {
        var files = new List<string>();
        foreach (var top in new[] { "src", "tests" })
        {
            var directory = Path.Combine(root, top);
            if (!Directory.Exists(directory))
            {
                continue;
            }

            files.AddRange(Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
                .Where(f => (f.EndsWith(".csproj", StringComparison.Ordinal) || f.EndsWith(".cs", StringComparison.Ordinal))
                    && !f.Contains("/bin/", StringComparison.Ordinal) && !f.Contains("/obj/", StringComparison.Ordinal) && !f.Contains("/node_modules/", StringComparison.Ordinal)));
        }

        return new SourceTree(files, f => File.ReadAllText(Path.Combine(root, f)));
    }

    public static SourceTree InMemory(IReadOnlyDictionary<string, string> files) => new([.. files.Keys], f => files[f]);
}
