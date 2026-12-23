using System.Text.Json;
using Prism.Agents.Sandbox;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Abstractions.Tests;

/// <summary>WP-6.1 and WP-3.3: the records of the sandbox port and of a tenant's policy are values: equal by value, immutable once made, and
/// round-tripped by JSON as a store keeps them (design 10, section 1; design 09, section 2).</summary>
[Trait("Category", "Unit")]
public sealed class SandboxPortTests
{
    [Fact]
    public void A_request_is_equal_by_value_and_keeps_a_copy_of_its_inputs()
    {
        var inputs = new Dictionary<string, JsonElement> { ["n"] = JsonElement.Parse("1") };
        var a = new SandboxRequest("python", "print(1)") { Inputs = inputs, TimeLimit = TimeSpan.FromSeconds(5) };
        var b = new SandboxRequest("python", "print(1)") { Inputs = new Dictionary<string, JsonElement> { ["n"] = JsonElement.Parse("1") }, TimeLimit = TimeSpan.FromSeconds(5) };
        a.Should().Be(b);
        a.GetHashCode().Should().Be(b.GetHashCode());
        inputs["n"] = JsonElement.Parse("2");
        a.Inputs["n"].GetInt32().Should().Be(1, "the request keeps its own copy");
        a.Should().NotBe(b with { TimeLimit = null });
        a.Should().NotBe(new SandboxRequest("python", "print(2)"));
        a.Equals(null).Should().BeFalse();
        var blank = () => new SandboxRequest(" ", "x");
        blank.Should().Throw<ArgumentException>();
    }

    [Fact]
    public void A_descriptor_a_policy_and_a_network_are_equal_by_value()
    {
        var descriptor = new SandboxProviderDescriptor { Id = "container", Languages = ["python"], Platforms = ["linux"], Capabilities = SandboxCapabilities.Sessions, ConfiguredIsolation = SandboxIsolation.UserSpaceKernel };
        descriptor.Should().Be(descriptor with { Languages = ["python"] });
        descriptor.GetHashCode().Should().Be((descriptor with { }).GetHashCode());
        descriptor.Should().NotBe(descriptor with { Platforms = [] });
        descriptor.Should().NotBe(descriptor with { Id = "remote" });
        descriptor.Equals(null).Should().BeFalse();
        (descriptor!.Runs("PYTHON"), descriptor.Runs("javascript")).Should().Be((true, false));

        var policy = new SandboxPolicy { MinimumIsolation = SandboxIsolation.VirtualMachine, Limits = SandboxLimits.Default, NetworkDestinations = [new("pypi.org", 443)] };
        policy.Should().Be(policy with { NetworkDestinations = [new("PYPI.org", 443)] });
        policy.GetHashCode().Should().Be((policy with { }).GetHashCode());
        policy.Should().NotBe(policy with { NetworkDestinations = null });
        new SandboxPolicy().Should().NotBe(policy with { MinimumIsolation = null, Limits = null });
        new SandboxPolicy().Should().Be(new SandboxPolicy());
        policy.Equals(null).Should().BeFalse();

        var network = new SandboxNetwork { Destinations = [new("pypi.org", 443)] };
        (network.IsClosed, SandboxNetwork.None.IsClosed).Should().Be((false, true));
        network.Should().Be(new SandboxNetwork { Destinations = [new("pypi.org", 443)] }).And.NotBe(SandboxNetwork.None);
        network.GetHashCode().Should().Be(1);
        network.Equals(null).Should().BeFalse();
    }

    [Fact]
    public void Limits_narrow_to_a_ceiling_and_name_what_is_above_it_or_not_positive()
    {
        var ceiling = SandboxLimits.Default with { MemoryBytes = 100, Processors = 0.5, CpuTime = TimeSpan.FromSeconds(1) };
        var narrowed = SandboxLimits.Default.NarrowTo(ceiling);
        (narrowed.MemoryBytes, narrowed.Processors, narrowed.CpuTime, narrowed.WallClock).Should().Be((100L, 0.5, TimeSpan.FromSeconds(1), SandboxLimits.Default.WallClock));
        SandboxLimits.Default.Above(ceiling).Should().BeEquivalentTo("MemoryBytes", "Processors", "CpuTime");
        (SandboxLimits.Default with { Processors = double.NaN, OutputBytes = 0 }).NotPositive().Should().BeEquivalentTo("Processors", "OutputBytes");
        SandboxLimits.FromOptions(new SandboxLimitsOptions()).Should().Be(SandboxLimits.Default, "the options' defaults are the design's");
    }

    [Fact]
    public void A_tenants_settings_survive_JSON_as_a_store_keeps_them()
    {
        var settings = new TenantSettings
        {
            LimitCeiling = RunLimits.Default with { MaxSteps = 7 },
            Tools = new ToolPolicy { Allowed = ["find_order"], MaxRisk = Tools.ToolRisk.ReadOnly },
            CaptureContent = true,
            Sandbox = new SandboxPolicy { MinimumIsolation = SandboxIsolation.VirtualMachine, Limits = SandboxLimits.Default with { Processes = 8 }, NetworkDestinations = [new("pypi.org", 443)] },
        };
        var json = JsonSerializer.Serialize(settings);
        JsonSerializer.Deserialize<TenantSettings>(json).Should().Be(settings);
        JsonSerializer.Serialize(TenantId.System).Should().Be("\"$system\"");
        JsonSerializer.Deserialize<TenantId>("\"$system\"").Should().Be(TenantId.System);
        TenantId.TryParse("$system", out _).Should().BeFalse();
    }
}
