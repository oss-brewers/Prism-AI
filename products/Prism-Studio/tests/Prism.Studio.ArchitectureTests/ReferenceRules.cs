namespace Prism.Studio.ArchitectureTests;

/// <summary>The ten reference rules of design 01, section 3, as pure functions of a <see cref="ProjectGraph"/>. Each returns its violations,
/// and is vacuously satisfied while its subject does not exist.</summary>
public static class ReferenceRules
{
    /// <summary>The modules of design 01, section 2. Each is Prism.Studio.&lt;Module&gt; with a Prism.Studio.&lt;Module&gt;.Contracts.</summary>
    public static readonly string[] Modules = ["Identity", "Workspaces", "Design", "Catalogue", "Publishing", "Apps", "Channels", "Operate"];

    private static readonly string[] ComponentPrefixes = ["PrismAI.Agents", "PrismAI.Workflow", "PrismAI.Gateway"];
    private static readonly string[] RuntimeProjects = ["Prism.Studio.Runtime", "Prism.Studio.Nodes", "Prism.Studio.Planes.InProcess"];
    private static readonly string[] ContextProjects = ["Prism.Studio.Nodes.Context", "Prism.Studio.Planes.Context"];

    /// <summary>Model providers' SDKs: no project of Studio uses one (STU-PLT-1). Gateway's provider packages are a host's choice.</summary>
    public static readonly string[] ProviderPackages = ["Anthropic", "OpenAI", "Azure.AI.OpenAI", "OllamaSharp", "Microsoft.Extensions.AI.OpenAI", "Microsoft.Extensions.AI.Ollama", "Mscc.GenerativeAI"];

    public static bool IsModule(string name) => Modules.Any(m => name == $"Prism.Studio.{m}");

    public static bool IsModuleContracts(string name) => Modules.Any(m => name == $"Prism.Studio.{m}.Contracts");

    private static bool IsModuleOrContracts(string name) => IsModule(name) || IsModuleContracts(name);

    private static bool Matches(string package, string pattern) =>
        pattern.EndsWith('*') ? package.StartsWith(pattern[..^1], StringComparison.Ordinal) : package == pattern;

    /// <summary>Rule 1: a module references another module only through its Contracts project.</summary>
    public static IEnumerable<string> Rule1(ProjectGraph graph) =>
        from p in graph.Projects
        where IsModule(p.Name)
        from r in p.Projects
        where IsModule(r) && r != p.Name
        select $"{p.Name} references the module {r}; it may reference {r}.Contracts only";

    /// <summary>Rule 2: Abstractions references Microsoft.Extensions.AI.Abstractions, the Microsoft.Extensions abstraction packages and
    /// nothing of the suite.</summary>
    public static IEnumerable<string> Rule2(ProjectGraph graph)
    {
        var abstractions = graph.Find("Prism.Studio.Abstractions");
        if (abstractions is null)
        {
            yield break;
        }

        foreach (var project in abstractions.Projects)
        {
            yield return $"Prism.Studio.Abstractions references the project {project}";
        }

        foreach (var package in abstractions.Packages)
        {
            var allowed = package == "Microsoft.Extensions.AI.Abstractions"
                || (package.StartsWith("Microsoft.Extensions.", StringComparison.Ordinal) && package.EndsWith(".Abstractions", StringComparison.Ordinal))
                || package == "System.Text.Json";
            if (!allowed)
            {
                yield return $"Prism.Studio.Abstractions references the package {package}";
            }
        }
    }

    /// <summary>Rule 3: Canvas references Abstractions only, and does no I/O: no database, HTTP or web framework, and nothing of the suite.</summary>
    public static IEnumerable<string> Rule3(ProjectGraph graph)
    {
        var canvas = graph.Find("Prism.Studio.Canvas");
        if (canvas is null)
        {
            yield break;
        }

        foreach (var project in canvas.Projects.Where(p => p != "Prism.Studio.Abstractions"))
        {
            yield return $"Prism.Studio.Canvas references the project {project}";
        }

        string[] io = ["Npgsql*", "Microsoft.AspNetCore*", "Microsoft.Extensions.Http*", "Microsoft.EntityFrameworkCore*", "PrismAI.*", "Microsoft.Agents*"];
        foreach (var package in canvas.Packages.Where(p => io.Any(pattern => Matches(p, pattern))))
        {
            yield return $"Prism.Studio.Canvas references the package {package}, which does I/O or belongs to the suite";
        }
    }

    /// <summary>Rule 4: no module references a component's package.</summary>
    public static IEnumerable<string> Rule4(ProjectGraph graph) =>
        from p in graph.Projects
        where IsModuleOrContracts(p.Name)
        from package in p.Packages
        where package.StartsWith("PrismAI.", StringComparison.Ordinal)
        select $"the module project {p.Name} references the component package {package}; a module reaches a component through a plane";

    /// <summary>Rule 5: only Runtime, Nodes and Planes.InProcess reference Prism-Agents', Prism AI Workflow's and Prism Gateway's packages
    /// (and the hosts, which compose them). The conformance kit (T12.2) references Prism-Agents' contracts alone, which a guardrail is made of.</summary>
    public static IEnumerable<string> Rule5(ProjectGraph graph) =>
        from p in graph.Projects
        where p.IsSource && !RuntimeProjects.Contains(p.Name) && !ContextProjects.Contains(p.Name)
        from package in p.Packages
        where ComponentPrefixes.Any(prefix => package.StartsWith(prefix, StringComparison.Ordinal))
        where !(p.Name == "Prism.Studio.Extensions.Testing" && package == "PrismAI.Agents.Abstractions")
        select $"{p.Name} references {package}; only {string.Join(", ", RuntimeProjects)} may";

    /// <summary>Rule 6: only Nodes.Context and Planes.Context reference Prism-RAG's packages, and only the host references those two, besides the test
    /// projects of the context packages themselves (T10.1), which run in a process of their own, and the documents' tests (T12.6), which read the
    /// context plane's options to document them and run nothing of it.</summary>
    public static IEnumerable<string> Rule6(ProjectGraph graph)
    {
        foreach (var p in graph.Projects.Where(p => !ContextProjects.Contains(p.Name)))
        {
            foreach (var package in p.Packages.Where(x => x.StartsWith("PrismAI.RAG", StringComparison.Ordinal)))
            {
                yield return $"{p.Name} references {package}; only {string.Join(" and ", ContextProjects)} may";
            }

            if (!p.IsHost && !(p.IsTest && (ContextProjects.Any(c => p.Name == c + ".Tests") || p.Name == "Prism.Studio.Docs.Tests")))
            {
                foreach (var project in p.Projects.Where(ContextProjects.Contains))
                {
                    yield return $"{p.Name} references {project}; only a host may";
                }
            }
        }
    }

    /// <summary>Rule 7, the part a project file shows: no project references a model provider's SDK (STU-PLT-1). The part an assembly
    /// shows is <see cref="StudioRunsNothing"/>.</summary>
    public static IEnumerable<string> Rule7(ProjectGraph graph) =>
        from p in graph.Projects
        from package in p.Packages
        where ProviderPackages.Contains(package) || (p.IsSource && package.StartsWith("PrismAI.Gateway.Providers", StringComparison.Ordinal))
        select $"{p.Name} references the model provider package {package}";

    /// <summary>Rule 8: Runtime references no module.</summary>
    public static IEnumerable<string> Rule8(ProjectGraph graph)
    {
        var runtime = graph.Find("Prism.Studio.Runtime");
        if (runtime is null)
        {
            yield break;
        }

        foreach (var project in runtime.Projects.Where(IsModuleOrContracts))
        {
            yield return $"Prism.Studio.Runtime references the module project {project}; it reads artefacts through IPublishedArtifactReader";
        }
    }

    /// <summary>Rule 11: the fakes of Prism.Studio.Testing are for tests: no source project or host references them, and they reference
    /// Abstractions alone, so that a module's tests never depend on a component through them.</summary>
    public static IEnumerable<string> Rule11(ProjectGraph graph)
    {
        foreach (var p in graph.Projects.Where(p => !p.IsTest && p.Name != "Prism.Studio.Testing" && p.Projects.Contains("Prism.Studio.Testing")))
        {
            yield return $"{p.Name} references Prism.Studio.Testing, which only tests may";
        }

        if (graph.Find("Prism.Studio.Testing") is { } testing)
        {
            foreach (var project in testing.Projects.Where(p => p != "Prism.Studio.Abstractions"))
            {
                yield return $"Prism.Studio.Testing references {project}; it references Abstractions alone";
            }

            foreach (var package in testing.Packages)
            {
                yield return $"Prism.Studio.Testing references the package {package}; it references Abstractions alone";
            }
        }
    }

    /// <summary>Rule 10, the part the solution shows: the web client lives in src/Web and the server is its only API (the client's own test,
    /// WebUsesPublicApi.test.ts, holds the rest from T5.7). No .NET project references the web client's folder.</summary>
    public static IEnumerable<string> Rule10(ProjectGraph graph) =>
        from p in graph.Projects
        where p.Folder.StartsWith("src/Web/", StringComparison.Ordinal)
        select $"{p.Name} is a .NET project inside src/Web, which holds the web client only";
}
