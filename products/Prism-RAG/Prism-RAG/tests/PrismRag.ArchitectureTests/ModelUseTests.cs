using System.Reflection;
using System.Text.RegularExpressions;
using PrismRag.Abstractions.Models;

namespace PrismRag.ArchitectureTests;

/// <summary>
/// Every model call of the knowledge side names its feature (work package C1.2): the first argument of each
/// <c>new ModelUse(…)</c> is a feature of <see cref="ModelFeatures"/>, directly, through one of its builders, or through a
/// constant whose value is one.
/// </summary>
public sealed partial class ModelUseTests
{
    private static readonly string[] _knowledgeModules = ["Knowledge", "Ingestion", "Compilation", "Retrieval", "Memory", "Connectors", "Templates"];

    [Fact]
    public void Every_model_use_of_the_knowledge_side__names_a_feature_of_the_committed_list()
    {
        var constants = KnowledgeFeatureConstants();
        var problems = new List<string>();
        foreach (var file in KnowledgeSources())
        {
            var text = File.ReadAllText(file);
            foreach (Match use in ModelUseRegex().Matches(text))
            {
                var argument = use.Groups["feature"].Value.Trim();
                var known = argument.StartsWith("ModelFeatures.", StringComparison.Ordinal)
                    || argument.StartsWith("StepFeature(", StringComparison.Ordinal)
                    || argument.StartsWith("Feature(", StringComparison.Ordinal)
                    || (constants.TryGetValue(argument.Split('.').Last(), out var value) && ModelFeatures.IsKnown(value));
                if (!known)
                {
                    problems.Add($"{Path.GetRelativePath(Product.SolutionRoot, file)}: new ModelUse({argument}, …) names no feature of ModelFeatures.");
                }
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    [Fact]
    public void The_feature_constants_of_the_knowledge_side__are_in_the_committed_list()
    {
        var unknown = KnowledgeFeatureConstants().Where(pair => !ModelFeatures.IsKnown(pair.Value) && !ModelFeatures.Prefixes.Any(prefix => prefix == pair.Value)).Select(pair => $"{pair.Key} = {pair.Value}").ToList();

        Assert.True(unknown.Count == 0, string.Join("\n", unknown));
    }

    [Theory]
    [InlineData("ingestion.embed", true)]
    [InlineData("ingestion.enrich.keywords", true)]
    [InlineData("compilation.graph", true)]
    [InlineData("ingestion.enrich.", false)]
    [InlineData("chat", false)]
    public void Is_known__accepts_the_list_and_the_built_names(string feature, bool expected) =>
        Assert.Equal(expected, ModelFeatures.IsKnown(feature));

    [Fact]
    public void No_knowledge_module__references_the_models_module_contracts()
    {
        var referencing = Product.Assemblies
            .Where(assembly => _knowledgeModules.Any(module => assembly.GetName().Name == $"PrismRag.{module}"))
            .Where(assembly => assembly.GetReferencedAssemblies().Any(reference => reference.Name == "PrismRag.Models.Contracts"))
            .Select(assembly => assembly.GetName().Name)
            .ToList();

        Assert.Empty(referencing);
    }

    private static IEnumerable<string> KnowledgeSources() =>
        _knowledgeModules
            .Select(module => Path.Combine(Product.SolutionRoot, "src", "Modules", module))
            .Where(Directory.Exists)
            .SelectMany(folder => Directory.EnumerateFiles(folder, "*.cs", SearchOption.AllDirectories))
            .Where(file => !file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal) && !file.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal));

    /// <summary>The string constants named after features in the knowledge modules' assemblies, by name.</summary>
    private static Dictionary<string, string> KnowledgeFeatureConstants()
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var assembly in Product.Assemblies.Where(a => _knowledgeModules.Any(module => a.GetName().Name == $"PrismRag.{module}")))
        {
            foreach (var field in assembly.GetTypes().SelectMany(type => type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static)))
            {
                if (field.IsLiteral && field.FieldType == typeof(string) && field.Name.EndsWith("Feature", StringComparison.Ordinal) && field.GetRawConstantValue() is string value)
                {
                    result.TryAdd(field.Name, value);
                }
            }
        }

        return result;
    }

    [GeneratedRegex(@"new ModelUse\((?<feature>[^,)]+(\([^()]*\))?)")]
    private static partial Regex ModelUseRegex();
}

/// <summary>The infrastructure stands alone (C1.3): it references no module's contracts, by project or by assembly.</summary>
public sealed class InfrastructureIndependenceTests
{
    [Fact]
    public void The_infrastructure_assembly__references_no_module()
    {
        var infrastructure = Product.Assemblies.Single(assembly => assembly.GetName().Name == "PrismRag.Infrastructure");
        var modules = ArchitectureRules.Modules.SelectMany(module => new[] { $"PrismRag.{module}", $"PrismRag.{module}.Contracts" }).ToHashSet(StringComparer.Ordinal);

        Assert.DoesNotContain(infrastructure.GetReferencedAssemblies(), reference => reference.Name is not null && modules.Contains(reference.Name));
    }
}
