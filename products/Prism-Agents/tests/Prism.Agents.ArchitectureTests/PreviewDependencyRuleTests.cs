namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-0.4: no packable project of version 1.0 references a prerelease package or a member marked experimental (design 01, section 3,
/// rules 4 and 5; PLT-4).</summary>
[Trait("Category", "Unit")]
public sealed class PreviewDependencyRuleTests
{
    // The adapter files allowed to suppress an experimental diagnostic: the framework's compaction strategies (design 07, section 3) and the
    // constructors of its provider contexts, which Agent Framework 1.29 marks for evaluation (design 07, section 4; WP-5.2, WP-5.3).
    private static readonly string[] AllowedSuppressions = ["Prism.Agents/Contexts/FrameworkCompaction.cs", "Prism.Agents/Contexts/FrameworkContext.cs"];

    [Fact]
    public void No_packable_project_references_a_prerelease_package()
    {
        SolutionModel.SourceProjects.Except(SolutionModel.Previews).SelectMany(p => Rules.NoPrereleasePackages(p, SolutionModel.Resolved(p))).Should().BeEmpty();
    }

    [Fact]
    public void No_public_signature_uses_an_experimental_type()
    {
        Rules.NoExperimentalSurface(PublicSurface.Types(SolutionModel.Assemblies.Where(a => !SolutionModel.Previews.Contains(a.GetName().Name!)))).Should().BeEmpty();
    }

    [Fact]
    public void A_preview_package_is_left_out_by_name_versioned_as_a_preview_and_built_from_its_own_solution_filter()
    {
        // WP-7.5 (design 01, section 3, rule 4; PLT-4): a package that references a preview is itself a preview, apart from version 1.0.
        foreach (var preview in SolutionModel.Previews)
        {
            SolutionModel.SourceProjects.Should().Contain(preview);
            var version = System.Xml.Linq.XDocument.Load(Path.Combine(SolutionModel.Root, "src", preview, preview + ".csproj")).Descendants("Version").Single().Value;
            version.Should().Contain("-preview", $"{preview} is versioned as a preview");
            var filter = Path.Combine(SolutionModel.Root, preview + ".slnf");
            File.Exists(filter).Should().BeTrue($"{preview} builds from a solution filter of its own");
            File.ReadAllText(filter).Should().Contain($"src\\\\{preview}\\\\{preview}.csproj");
        }

        File.ReadAllText(Path.Combine(SolutionModel.Root, "build.ps1")).Should().Contain("function Get-ReleaseProjects", "the release packs leave the previews out");
    }

    [Fact]
    public void An_experimental_diagnostic_is_suppressed_only_in_the_listed_adapter_files()
    {
        var props = Path.Combine(SolutionModel.Root, "Directory.Build.props");
        SolutionModel.SourceProjects.SelectMany(p => SolutionModel.SourceFiles(p).Append(Path.Combine(SolutionModel.Root, "src", p, p + ".csproj")))
            .Append(props).SelectMany(f => Rules.ExperimentalSuppressions(f, File.ReadAllText(f), AllowedSuppressions)).Should().BeEmpty();
    }
}
