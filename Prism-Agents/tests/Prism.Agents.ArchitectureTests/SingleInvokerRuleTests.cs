using Microsoft.Extensions.AI;

namespace Prism.Agents.ArchitectureTests;

/// <summary>WP-2.2: no tool runs outside the tool pipeline (plan 03, exit criterion 1; design 06, section 2): in the source projects, only
/// <c>ToolCallPipeline</c> calls <see cref="AIFunction.InvokeAsync"/>, so every call passes screening, the journal and the audit record.</summary>
[Trait("Category", "Unit")]
public sealed class SingleInvokerRuleTests
{
    [Fact]
    public void Only_the_tool_pipeline_calls_a_tools_function()
    {
        SolutionModel.Assemblies.Should().Contain(a => a.GetName().Name == "Prism.Agents");
        Rules.SingleToolInvoker(SolutionModel.Assemblies, Rules.ToolInvokers).Should().BeEmpty();
    }

    [Fact]
    public void The_rule_finds_a_call_and_allows_the_pipeline()
    {
        var core = SolutionModel.Assemblies.Single(a => a.GetName().Name == "Prism.Agents");
        Rules.SingleToolInvoker([core], []).Should().NotBeEmpty("the pipeline itself calls the function, and is found when it is not allowed")
            .And.OnlyContain(v => v.StartsWith("Prism.Agents.Tools.Pipeline.ToolCallPipeline", StringComparison.Ordinal));
        Rules.SingleToolInvoker([typeof(SingleInvokerRuleTests).Assembly], Rules.ToolInvokers).Should().ContainSingle()
            .Which.Should().StartWith("Prism.Agents.ArchitectureTests.Fixtures.InvokesATool", "a fixture that calls a tool directly is a violation");
    }

    [Fact]
    public void Outside_the_pipeline_only_the_tool_suite_of_the_conformance_package_calls_a_function()
    {
        var conformance = SolutionModel.Assemblies.Single(a => a.GetName().Name == "Prism.Agents.Conformance");
        Rules.SingleToolInvoker([conformance], ["Prism.Agents.Tools.Pipeline.ToolCallPipeline"]).Should().NotBeEmpty()
            .And.OnlyContain(v => v.StartsWith("Prism.Agents.Conformance.Tools.ToolProviderConformanceTests`1", StringComparison.Ordinal),
                "TCK-TOOL tests a provider's functions outside a run (WP-2.3); no other type of the package calls one");
    }
}
