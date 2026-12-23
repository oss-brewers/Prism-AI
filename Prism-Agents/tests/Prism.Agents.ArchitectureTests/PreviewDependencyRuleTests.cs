namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-0.4: no packable project of version 1.0 references a prerelease package or a member marked experimental (design 01, section 3,
/// rules 4 and 5; PLT-4).</summary>
[Trait("Category", "Unit")]
public sealed class PreviewDependencyRuleTests
{
    // The adapter files allowed to suppress an experimental diagnostic (design 07, section 3: the compaction strategies). None yet.
    private static readonly string[] AllowedSuppressions = [];

    [Fact]
    public void No_packable_project_references_a_prerelease_package()
    {
        SolutionModel.SourceProjects.SelectMany(p => Rules.NoPrereleasePackages(p, SolutionModel.Resolved(p))).Should().BeEmpty();
    }

    [Fact]
    public void No_public_signature_uses_an_experimental_type()
    {
        Rules.NoExperimentalSurface(PublicSurface.Types(SolutionModel.Assemblies)).Should().BeEmpty();
    }

    [Fact]
    public void An_experimental_diagnostic_is_suppressed_only_in_the_listed_adapter_files()
    {
        var props = Path.Combine(SolutionModel.Root, "Directory.Build.props");
        SolutionModel.SourceProjects.SelectMany(p => SolutionModel.SourceFiles(p).Append(Path.Combine(SolutionModel.Root, "src", p, p + ".csproj")))
            .Append(props).SelectMany(f => Rules.ExperimentalSuppressions(f, File.ReadAllText(f), AllowedSuppressions)).Should().BeEmpty();
    }
}
