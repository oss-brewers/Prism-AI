using System.Text.Json;

namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-7.5: decision D14's rule on what a project resolves, not only on what it declares. No source project may resolve a model provider's
/// SDK or a tokenizer through any package but those build/dependency-rules.json lists for it under <c>transitiveExceptions</c>; no source
/// assembly references a forbidden package's assembly, so that no code of Prism-Agents calls one; and a preview package resolves none at all.
/// The graph is each project's restore output (obj/project.assets.json), which names every package and the packages each depends on.</summary>
[Trait("Category", "Unit")]
public sealed class TransitivePackageRuleTests
{
    [Fact]
    public void No_source_project_resolves_a_forbidden_package_but_through_a_recorded_route()
    {
        SolutionModel.SourceProjects.SelectMany(p => TransitiveRoutes(p, SolutionModel.Graph(p), SolutionModel.ForbiddenPackages, SolutionModel.TransitiveExceptions))
            .Should().BeEmpty();
    }

    [Fact]
    public void A_preview_package_resolves_no_forbidden_package_by_any_route()
    {
        SolutionModel.Previews.Should().Contain("Prism.Agents.Protocols.A2A", "the Agent-to-Agent adapter serves the protocol without Agent Framework's hosting package (the owner's decision of 2026-12-24)");
        SolutionModel.Previews.SelectMany(p => TransitiveRoutes(p, SolutionModel.Graph(p), SolutionModel.ForbiddenPackages, new Dictionary<string, IReadOnlyList<string>>()))
            .Should().BeEmpty();
    }

    [Fact]
    public void No_source_assembly_references_a_forbidden_packages_assembly()
    {
        SolutionModel.Assemblies.SelectMany(a => a.GetReferencedAssemblies().Select(r => (Assembly: a.GetName().Name!, Reference: r.Name!)))
            .Where(x => SolutionModel.ForbiddenPackages.Any(f => SolutionModel.Matches(x.Reference, f)))
            .Select(x => $"{x.Assembly} references {x.Reference}").Should().BeEmpty();
    }

    [Fact]
    public void The_rule_finds_a_forbidden_package_that_arrives_by_another_route()
    {
        var graph = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase)
        {
            ["Microsoft.Agents.AI"] = ["Microsoft.ML.Tokenizers"],
            ["Microsoft.Agents.AI.Hosting.A2A.AspNetCore"] = ["Microsoft.ML.Tokenizers", "A2A.AspNetCore"],
            ["Microsoft.ML.Tokenizers"] = [],
            ["SomeWrapper"] = ["Tiktoken.Core"],
            ["Tiktoken.Core"] = [],
        };
        var exceptions = new Dictionary<string, IReadOnlyList<string>> { ["Microsoft.ML.Tokenizers"] = ["Microsoft.Agents.AI"] };

        TransitiveRoutes("Sample", graph, SolutionModel.ForbiddenPackages, exceptions).Should().BeEquivalentTo(
            "Sample resolves Microsoft.ML.Tokenizers through Microsoft.Agents.AI.Hosting.A2A.AspNetCore: a model provider's SDK or a tokenizer belongs to Prism Gateway (decision D14)",
            "Sample resolves Tiktoken.Core through SomeWrapper: a model provider's SDK or a tokenizer belongs to Prism Gateway (decision D14)");
        TransitiveRoutes("Sample", new Dictionary<string, IReadOnlyList<string>> { ["SharpToken"] = [] }, SolutionModel.ForbiddenPackages, exceptions)
            .Should().ContainSingle().Which.Should().Contain("resolves SharpToken directly");
    }

    /// <summary>Each forbidden package the graph holds, with each package that brings it and is not listed for it; a forbidden package that no
    /// package brings is the project's own reference.</summary>
    private static IEnumerable<string> TransitiveRoutes(string project, IReadOnlyDictionary<string, IReadOnlyList<string>> graph, IReadOnlyList<string> forbidden,
        IReadOnlyDictionary<string, IReadOnlyList<string>> exceptions)
    {
        foreach (var package in graph.Keys.Where(k => forbidden.Any(f => SolutionModel.Matches(k, f))).Order(StringComparer.Ordinal))
        {
            var parents = graph.Where(g => g.Value.Contains(package, StringComparer.OrdinalIgnoreCase)).Select(g => g.Key).Order(StringComparer.Ordinal).ToList();
            if (parents.Count == 0)
            {
                yield return $"{project} resolves {package} directly: a model provider's SDK or a tokenizer belongs to Prism Gateway (decision D14)";
            }

            var allowed = exceptions.GetValueOrDefault(package) ?? [];
            foreach (var parent in parents.Where(p => !allowed.Contains(p, StringComparer.OrdinalIgnoreCase)))
            {
                yield return $"{project} resolves {package} through {parent}: a model provider's SDK or a tokenizer belongs to Prism Gateway (decision D14)";
            }
        }
    }
}

/// <summary>The parts of the solution model that the transitive rule reads.</summary>
public static partial class SolutionModel
{
    // Read when asked, not in a static initializer: the order of the initializers of a partial class's files is not defined.

    /// <summary>The packages a forbidden package may arrive through, by the forbidden package.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> TransitiveExceptions =>
        Rules.Value.RootElement.TryGetProperty("transitiveExceptions", out var section)
            ? section.GetProperty("packages").EnumerateObject().ToDictionary(p => p.Name, p => (IReadOnlyList<string>)[.. p.Value.EnumerateArray().Select(e => e.GetString()!)],
                StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, IReadOnlyList<string>>();

    /// <summary>The preview packages, by project.</summary>
    public static IReadOnlyList<string> Previews => Rules.Value.RootElement.TryGetProperty("previews", out var section)
        ? [.. section.GetProperty("projects").EnumerateArray().Select(e => e.GetString()!)]
        : [];

    /// <summary>A source project's restore graph: every package it resolves, with the packages each depends on.</summary>
    public static IReadOnlyDictionary<string, IReadOnlyList<string>> Graph(string project)
    {
        var assets = Path.Combine(Root, "src", project, "obj", "project.assets.json");
        using var json = JsonDocument.Parse(File.ReadAllText(assets));
        var graph = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var target in json.RootElement.GetProperty("targets").EnumerateObject())
        {
            foreach (var library in target.Value.EnumerateObject().Where(l => l.Value.TryGetProperty("type", out var type) && type.GetString() == "package"))
            {
                var dependencies = library.Value.TryGetProperty("dependencies", out var d) ? d.EnumerateObject().Select(x => x.Name).ToList() : [];
                graph[library.Name.Split('/')[0]] = dependencies;
            }
        }

        return graph;
    }
}
