using Prism.Agents.Definition;
using Prism.Agents.Tools;

namespace Prism.Agents.Tests.Definition;

/// <summary>WP-1.1 and WP-2.1: every tool declares its risk class (TOOL-6), every class registers, and the class travels with the definition
/// and its configuration hash.</summary>
[Trait("Category", "Unit")]
public sealed class ToolRiskTests
{
    [Fact]
    public void A_tool_registered_with_no_risk_is_refused_at_build()
    {
        var build = () => Agents.Support().AddTool(Agents.Declaring("lookup", null)).Build();
        var error = build.Should().Throw<AgentConfigurationException>().Which.Errors.Should().ContainSingle().Which;
        (error.Code, error.Setting).Should().Be((AgentErrorCodes.ToolRiskMissing, "Tools[lookup].Risk"));
        error.Fix.Should().Contain("ToolRisk");
        var unknown = () => Agents.Support().AddTool(Agents.Declaring("lookup", "Harmless")).Build();
        unknown.Should().Throw<AgentConfigurationException>().Which.Errors.Single().Code.Should().Be(AgentErrorCodes.ToolRiskMissing);
    }

    [Theory]
    [InlineData(ToolRisk.Destructive)]
    [InlineData("statechanging")]
    public void A_risk_the_function_declares_is_taken(object declared)
    {
        var definition = Agents.Support().AddTool(Agents.Declaring("lookup", declared)).Build();
        definition.Tools.Single().Descriptor.Risk.Should().Be(declared is ToolRisk risk ? risk : ToolRisk.StateChanging);
    }

    [Fact]
    public void The_risk_travels_with_the_definition()
    {
        var definition = Agents.Support().AddTool(Agents.FindOrder, ToolRisk.ReadOnly).AddTool(Agents.Refund, ToolRisk.Destructive).Build();
        definition.Tools.Select(t => t.Descriptor.Risk).Should().Equal(ToolRisk.ReadOnly, ToolRisk.Destructive);
        definition.Tools.Select(t => t.Descriptor.IsParallelSafe).Should().Equal(true, false);
        (definition with { Tools = [definition.Tools[1] with { Descriptor = definition.Tools[1].Descriptor with { Risk = ToolRisk.StateChanging } }] })
            .Should().NotBe(definition with { Tools = [definition.Tools[1]] }, "the risk is part of the definition's value");
        new ApprovalRule { MinimumRisk = ToolRisk.StateChanging, Approvers = ["user:ana"] }.Covers(definition.Tools[1].Descriptor).Should().BeTrue();
        new ApprovalRule { MinimumRisk = ToolRisk.StateChanging, Approvers = ["user:ana"] }.Covers(definition.Tools[0].Descriptor).Should().BeFalse();
    }

    [Theory]
    [InlineData(ToolRisk.ReadOnly)]
    [InlineData(ToolRisk.StateChanging)]
    [InlineData(ToolRisk.Destructive)]
    public void Every_risk_level_registers(ToolRisk risk)
    {
        Agents.Support().AddTool(Agents.FindOrder, risk).Build().Tools.Single().Descriptor.Risk.Should().Be(risk);
    }

    [Fact]
    public void The_risk_is_part_of_the_configuration_hash()
    {
        var readOnly = Agents.Support().AddTool(Agents.FindOrder, ToolRisk.ReadOnly).Build();
        var destructive = Agents.Support().AddTool(Agents.FindOrder, ToolRisk.Destructive).Build();

        AgentConfigurationHasher.ComputeHash(readOnly).Should().NotBe(AgentConfigurationHasher.ComputeHash(destructive));
        AgentConfigurationHasher.CanonicalForm(destructive).GetProperty("tools")[0].GetProperty("risk").GetString().Should().Be("Destructive");
        AgentConfigurationHasher.ComputeHash(readOnly).Should().Be(AgentConfigurationHasher.ComputeHash(Agents.Support().AddTool(Agents.FindOrder, ToolRisk.ReadOnly, t => t.Timeout = TimeSpan.FromSeconds(5)).Build()),
            "a tool's settings beyond its declaration and risk are not in the hash");
    }
}
