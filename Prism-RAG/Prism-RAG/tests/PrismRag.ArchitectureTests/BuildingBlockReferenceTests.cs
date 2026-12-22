using System.Reflection;

namespace PrismRag.ArchitectureTests;

/// <summary>
/// The reference rules for the building blocks, from section 3.1 of the solution structure document.
/// A building block may reference only the building blocks listed for it here.
/// </summary>
public class BuildingBlockReferenceTests
{
    private const string ProductPrefix = "PrismRag.";

    public static TheoryData<string, string[]> AllowedReferences => new()
    {
        { "PrismRag.SharedKernel", [] },
        { "PrismRag.Abstractions", ["PrismRag.SharedKernel"] },
        { "PrismRag.Abstractions.Agents", ["PrismRag.SharedKernel", "PrismRag.Abstractions"] },
        // The identity contracts for the workspace context, which the tenancy of the infrastructure implements (WP-1.2).
        { "PrismRag.Plugins.Sdk", ["PrismRag.SharedKernel", "PrismRag.Abstractions", "PrismRag.Abstractions.Agents"] },
        {
            "PrismRag.AI",
            ["PrismRag.SharedKernel", "PrismRag.Abstractions", "PrismRag.Abstractions.Agents", "PrismRag.Infrastructure", "PrismRag.Models.Contracts", "PrismRag.Retrieval.Contracts", "PrismRag.Memory.Contracts"]
        },
        { "PrismRag.ServiceDefaults", [] },
    };

    [Theory]
    [MemberData(nameof(AllowedReferences))]
    public void Building_block__references_only_the_building_blocks_it_is_allowed_to(string assemblyName, string[] allowed)
    {
        var references = ProductReferencesOf(assemblyName);

        references.Should().BeSubsetOf(allowed);
    }

    [Fact]
    public void SharedKernel__references_nothing_outside_the_base_class_library()
    {
        var references = Assembly.Load("PrismRag.SharedKernel")
            .GetReferencedAssemblies()
            .Select(reference => reference.Name!);

        references.Should().OnlyContain(
            name => name == "netstandard" || name == "System" || name.StartsWith("System.", StringComparison.Ordinal));
    }

    private static string[] ProductReferencesOf(string assemblyName) =>
        [.. Assembly.Load(assemblyName)
            .GetReferencedAssemblies()
            .Select(reference => reference.Name!)
            .Where(name => name.StartsWith(ProductPrefix, StringComparison.Ordinal))];
}
