namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-0.4: nothing reaches a non-public member of the framework (design 01, section 3, rule 7; PLT-3).</summary>
[Trait("Category", "Unit")]
public sealed class FrameworkInternalsRuleTests
{
    [Fact]
    public void No_source_reflects_over_non_public_members_or_reaches_internals()
    {
        SolutionModel.SourceProjects.SelectMany(SolutionModel.SourceFiles).SelectMany(f => Rules.NoFrameworkInternals(f, File.ReadAllText(f))).Should().BeEmpty();
    }

    [Fact]
    public void Internals_are_visible_to_the_project_s_own_tests_only_never_to_a_framework_assembly()
    {
        SolutionModel.Assemblies.SelectMany(Rules.InternalsVisibleOnlyToTests).Should().BeEmpty();
    }
}
