namespace Prism.Studio.Design.Tests;

/// <summary>The kinds of resource the Design module owns (T5.6; L08, section 3).</summary>
public sealed class DesignResourcesTests
{
    [Fact]
    public void The_module_owns_solutions_and_designs_and_nothing_else()
    {
        DesignResources.All.Should().Equal("solution", "design");
        DesignResources.Owns("design").Should().BeTrue();
        DesignResources.Owns("Design").Should().BeFalse("kinds are compared exactly");
        DesignResources.Owns("workspace").Should().BeFalse();
    }
}
