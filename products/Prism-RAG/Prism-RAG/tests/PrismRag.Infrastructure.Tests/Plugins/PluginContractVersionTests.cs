using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Plugins;
using PrismRag.Infrastructure.Plugins;

namespace PrismRag.Infrastructure.Tests.Plugins;

/// <summary>
/// Contract version 2.0 (C3.6, L01 section 7): the ports of the carve-out are gone. A plugin built for 1.x that implements
/// only ports that stay loads; one that implements a removed port is refused with the port and where it went.
/// </summary>
[Trait("Category", "Unit")]
public sealed class PluginContractVersionTests
{
    public static TheoryData<string> RemovedPorts => [.. PortId.Removed.Keys];

    [Theory]
    [MemberData(nameof(RemovedPorts))]
    public void A_manifest_of_1_x_that_implements_a_removed_port__is_refused_with_where_the_port_went(string port)
    {
        var manifest = TestPlugins.Manifest("test.old", new PortId(port), PortId.FusionStrategy) with { ContractVersion = "1.0" };

        var act = () => Load([TestPlugins.Candidate(manifest, builder => builder.AddFusionStrategy<FakeFusion>())], TestPlugins.Enable("test.old"));

        var exception = act.Should().Throw<PluginLoadException>().Which;
        exception.PluginId.Should().Be("test.old");
        exception.Message.Should().Contain(port).And.Contain(PortId.Removed[port]).And.Contain("2.0");
    }

    [Theory]
    [InlineData("1.0")]
    [InlineData("1.7")]
    [InlineData("2.0")]
    public void A_manifest_that_implements_only_ports_that_stay__loads(string contractVersion)
    {
        var manifest = TestPlugins.Manifest("test.kept", PortId.FusionStrategy) with { ContractVersion = contractVersion };

        var registry = Load([TestPlugins.Candidate(manifest, builder => builder.AddFusionStrategy<FakeFusion>())], TestPlugins.Enable("test.kept"));

        registry.Registrations.Should().ContainSingle().Which.Port.Should().Be(PortId.FusionStrategy);
    }

    [Fact]
    public void The_host_implements_2_1__and_no_removed_port_is_a_port_any_more()
    {
        ContractVersion.Current.Should().Be("2.1");
        ContractVersion.IsCompatible("1.3").Should().BeTrue();
        ContractVersion.IsCompatible("2.0").Should().BeTrue("a plugin of 2.0 runs on a 2.1 host, which only added a port");
        ContractVersion.IsCompatible("2.2").Should().BeFalse();
        PortId.Infrastructure.Select(port => port.Value).Should().NotIntersectWith(PortId.Removed.Keys);
        PortId.Removed.Keys.Should().BeEquivalentTo(["Sandbox", "WorkflowHost", "ModelProvider", "Channel", "AgentTool", "WorkflowNode", "ContextProvider", "ProtocolAdapter"]);
    }

    private static PluginRegistry Load(PluginCandidate[] plugins, (string Key, string? Value)[] settings)
    {
        var configuration = Config.From(settings);
        return PluginHost.Load(new ServiceCollection(), configuration, new FakeHostEnvironment(), PluginCatalog.FromCandidates(plugins), PluginLoadOptions.FromConfiguration(configuration));
    }
}
