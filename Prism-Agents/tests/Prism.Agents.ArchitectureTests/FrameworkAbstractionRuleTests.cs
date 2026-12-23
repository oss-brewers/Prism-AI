namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-0.4: models are IChatClient, tools AIFunction, agents AIAgent; no public type stands in for one, and no public signature uses a
/// provider's type (design 01, section 3, rule 6; PLT-2, MDL-1, STO-1).</summary>
[Trait("Category", "Unit")]
public sealed class FrameworkAbstractionRuleTests
{
    [Fact]
    public void No_public_signature_uses_a_provider_s_type_and_no_public_type_duplicates_a_framework_abstraction()
    {
        Rules.FrameworkAbstractionsOnly(PublicSurface.Types(SolutionModel.Assemblies)).Should().BeEmpty();
    }

    [Fact]
    public void Tools_are_the_framework_s_AIFunction()
    {
        typeof(Testing.FakeTool).IsSubclassOf(typeof(Microsoft.Extensions.AI.AIFunction)).Should().BeTrue("a tool of the testing package is an AIFunction, not a type of its own");
    }
}
