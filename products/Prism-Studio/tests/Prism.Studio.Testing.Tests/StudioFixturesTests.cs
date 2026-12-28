using System.Text.Json;

namespace Prism.Studio.Testing.Tests;

/// <summary>T12.1: the testing package carries the fixture canvases and plans.</summary>
public sealed class StudioFixturesTests
{
    [Fact]
    public void The_package_carries_a_canvas_of_each_kind_with_the_plans()
    {
        StudioFixtures.Canvases.Should().Contain(["agent-support", "team-supervisor", "flow-triage", "context-handbook"]);
        StudioFixtures.Canvases.Should().NotContain(c => c.EndsWith(".plan", StringComparison.Ordinal) || c.EndsWith(".canonical", StringComparison.Ordinal) || c.EndsWith(".templates", StringComparison.Ordinal));
        foreach (var name in StudioFixtures.Canvases)
        {
            StudioFixtures.Canvas(name).GetProperty("kind").ValueKind.Should().Be(JsonValueKind.String, name);
        }

        StudioFixtures.CompiledPlan("agent-support")!.Value.GetProperty("plan").GetString().Should().Be("prism.studio/agent/1");
        StudioFixtures.CompiledPlan("flow-triage")!.Value.GetProperty("plan").GetString().Should().Be("prism.studio/flow/1");
        StudioFixtures.CompiledPlan("context-handbook").Should().BeNull("a context layer has no plan in the fixtures");
        StudioFixtures.Plans.Should().Contain(["minimal", "tools"]);
        StudioFixtures.Plan("minimal").GetProperty("plan").GetString().Should().Be("prism.studio/agent/1");
        var unknown = () => StudioFixtures.Canvas("nowhere");
        unknown.Should().Throw<ArgumentException>();
    }
}
