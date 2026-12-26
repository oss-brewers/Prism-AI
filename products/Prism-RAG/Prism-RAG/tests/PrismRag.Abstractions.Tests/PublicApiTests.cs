using System.Reflection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Plugins;

namespace PrismRag.Abstractions.Tests;

/// <summary>
/// The public-API analyzer fails the build when the surface and the committed baseline differ. These tests
/// guard the guard: they fail if the baseline is emptied, or if the analyzer is switched off and a type is
/// added without it.
/// </summary>
public sealed class PublicApiTests
{
    public static TheoryData<string> ContractAssemblies => ["PrismRag.Abstractions", "PrismRag.Abstractions.Agents"];

    [Theory]
    [MemberData(nameof(ContractAssemblies))]
    public void Baseline__names_every_public_type_of_the_assembly(string assemblyName)
    {
        var baseline = ReadBaseline(assemblyName);

        var missing = Assembly(assemblyName).GetExportedTypes()
            .Select(type => type.FullName!.Replace('+', '.'))
            .Select(name => name.Contains('`', StringComparison.Ordinal) ? name[..name.IndexOf('`', StringComparison.Ordinal)] : name)
            .Where(name => !baseline.Any(line => line.StartsWith(name, StringComparison.Ordinal)))
            .ToArray();

        missing.Should().BeEmpty("every public type must be in PublicAPI.Shipped.txt or PublicAPI.Unshipped.txt");
    }

    [Theory]
    [MemberData(nameof(ContractAssemblies))]
    public void Baseline__names_no_type_the_assembly_does_not_have(string assemblyName)
    {
        var types = Assembly(assemblyName).GetExportedTypes().Select(type => type.FullName!.Replace('+', '.')).ToHashSet(StringComparer.Ordinal);

        // A line that declares a type is the bare full name of the type, with nothing after it.
        var declared = ReadBaseline(assemblyName)
            .Where(line => line.StartsWith("PrismRag.", StringComparison.Ordinal) && !line.Contains(' ', StringComparison.Ordinal) && !line.Contains('(', StringComparison.Ordinal))
            .Where(line => !line.Contains(".get", StringComparison.Ordinal) && !line.Contains(".init", StringComparison.Ordinal) && !line.Contains(".set", StringComparison.Ordinal))
            .Select(line => line.Contains('<', StringComparison.Ordinal) ? line[..line.IndexOf('<', StringComparison.Ordinal)] : line)
            .ToArray();

        declared.Should().NotBeEmpty();
        declared.Should().OnlyContain(name => types.Any(type => type == name || type.StartsWith(name + "`", StringComparison.Ordinal)));
    }

    [Fact]
    public void Baseline__is_committed_at_contract_version_1_0()
    {
        ContractVersion.Current.Should().Be("1.0");
        ReadBaseline("PrismRag.Abstractions").Should().Contain("const PrismRag.Abstractions.Plugins.ContractVersion.Current = \"1.0\" -> string!");
    }

    private static Assembly Assembly(string name) =>
        name == "PrismRag.Abstractions" ? typeof(IPrismRagPlugin).Assembly : typeof(IAgentToolProvider).Assembly;

    private static string[] ReadBaseline(string assemblyName)
    {
        var directory = Path.Combine(SolutionRoot(), "src", "BuildingBlocks", assemblyName);
        string[] files = [Path.Combine(directory, "PublicAPI.Shipped.txt"), Path.Combine(directory, "PublicAPI.Unshipped.txt")];

        files.Should().OnlyContain(file => File.Exists(file));
        return [.. files.SelectMany(File.ReadAllLines).Where(line => line.Length > 0 && !line.StartsWith('#', StringComparison.Ordinal))];
    }

    private static string SolutionRoot()
    {
        for (var directory = new DirectoryInfo(AppContext.BaseDirectory); directory is not null; directory = directory.Parent)
        {
            if (File.Exists(Path.Combine(directory.FullName, "PrismRag.slnx")))
            {
                return directory.FullName;
            }
        }

        throw new InvalidOperationException("The solution root was not found above the test output directory.");
    }
}
