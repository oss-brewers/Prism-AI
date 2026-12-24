using Prism.Agents.Sandbox;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Tests.Tenants;

/// <summary>WP-3.3: a tenant's setting may narrow the deployment's and never widen it (design 09, section 2; TEN-5). For each setting a
/// narrower value and an equal one are accepted and a wider one is refused, naming the field; a stored value that became wider than a
/// lowered deployment value is clamped and reported.</summary>
[Trait("Category", "Unit")]
public sealed class SettingsNarrowingTests
{
    private static readonly SandboxDestination Pypi = new("pypi.org", 443);
    private static readonly SandboxDestination Files = new("files.example", 443);
    private static readonly SandboxDestination Elsewhere = new("elsewhere.example", 443);

    // The deployment: a ceiling of 200 steps, two tools up to StateChanging, content capture on, a user-space kernel, two destinations.
    private static DeploymentPolicy Deployment(Action<PrismAgentsOptions>? change = null)
    {
        var options = new PrismAgentsOptions();
        options.Tools.Allowed = ["find_order", "refund_order"];
        options.Tools.MaxRisk = ToolRisk.StateChanging;
        options.Telemetry.CaptureContent = true;
        options.Sandbox.MinimumIsolation = SandboxIsolation.UserSpaceKernel;
        options.Sandbox.AllowedDestinations = ["pypi.org:443", "FILES.example:443"];
        options.Tools.HostedTools = [HostedToolKind.WebSearch, HostedToolKind.CodeInterpreter];
        change?.Invoke(options);
        return DeploymentPolicy.From(options);
    }

    public static TheoryData<string> Fields() => ["LimitCeiling:MaxSteps", "Tools:MaxRisk", "Tools:Allowed", "CaptureContent", "Sandbox:MinimumIsolation", "Sandbox:Limits", "Sandbox:NetworkDestinations", "Tools:HostedTools"];

    // For each field: a narrower value, the deployment's own value, and a wider one.
    private static (TenantSettings Narrower, TenantSettings Equal, TenantSettings Wider, string WiderField) Values(string field) => field switch
    {
        "LimitCeiling:MaxSteps" => (new() { LimitCeiling = RunLimits.FromOptions(new LimitsOptions().Ceiling) with { MaxSteps = 10 } },
            new() { LimitCeiling = RunLimits.FromOptions(new LimitsOptions().Ceiling) }, new() { LimitCeiling = RunLimits.FromOptions(new LimitsOptions().Ceiling) with { MaxSteps = 201 } },
            "LimitCeiling:MaxSteps"),
        "Tools:MaxRisk" => (new() { Tools = new ToolPolicy { MaxRisk = ToolRisk.ReadOnly } }, new() { Tools = new ToolPolicy { MaxRisk = ToolRisk.ReadOnly } },
            new() { Tools = new ToolPolicy { MaxRisk = ToolRisk.StateChanging } }, "Tools:MaxRisk"),
        "Tools:Allowed" => (Allowed("find_order"), Allowed("find_order", "refund_order"), Allowed("find_order", "delete_account"), "Tools:Allowed:delete_account"),
        "CaptureContent" => (new() { CaptureContent = false }, new() { CaptureContent = true }, new() { CaptureContent = true }, "CaptureContent"),
        "Sandbox:MinimumIsolation" => (Minimum(SandboxIsolation.VirtualMachine), Minimum(SandboxIsolation.UserSpaceKernel), Minimum(SandboxIsolation.SharedKernel), "Sandbox:MinimumIsolation"),
        "Sandbox:Limits" => (Limits(SandboxLimits.Default with { MemoryBytes = 64L * 1024 * 1024 }), Limits(SandboxLimits.Default),
            Limits(SandboxLimits.Default with { WallClock = TimeSpan.FromMinutes(5) }), "Sandbox:Limits:WallClock"),
        "Tools:HostedTools" => (Hosted(HostedToolKind.WebSearch), Hosted(HostedToolKind.WebSearch, HostedToolKind.CodeInterpreter),
            Hosted(HostedToolKind.WebSearch, HostedToolKind.McpServer), "Tools:HostedTools:McpServer"),
        _ => (Destinations(Pypi), Destinations(Pypi, Files), Destinations(Pypi, Elsewhere), "Sandbox:NetworkDestinations:elsewhere.example:443"),
    };

    [Theory]
    [MemberData(nameof(Fields))]
    public void A_narrower_and_an_equal_value_are_accepted_and_a_wider_one_is_refused_naming_the_field(string field)
    {
        var (narrower, equal, wider, widerField) = Values(field);
        var deployment = field switch
        {
            "CaptureContent" => Deployment(o => o.Telemetry.CaptureContent = false),
            "Tools:MaxRisk" => Deployment(o => o.Tools.MaxRisk = ToolRisk.ReadOnly),
            _ => Deployment(),
        };
        SettingsNarrowing.Check(narrower, deployment).Should().BeEmpty($"a narrower {field} is accepted");
        if (field != "CaptureContent")
        {
            SettingsNarrowing.Check(equal, deployment).Should().BeEmpty($"an equal {field} is accepted");
        }
        else
        {
            SettingsNarrowing.Check(equal, Deployment()).Should().BeEmpty("content capture on for both is accepted");
        }

        var errors = SettingsNarrowing.Check(wider, deployment);
        errors.Should().ContainSingle().Which.Should().Match<ConfigurationError>(e => e.Code == AgentErrorCodes.SettingsExceedsDeployment && e.Setting == widerField && e.Fix.Length > 0);
    }

    [Theory]
    [MemberData(nameof(Fields))]
    public void A_stored_value_that_became_wider_than_a_lowered_deployment_value_is_clamped_and_reported(string field)
    {
        var (_, stored, _, _) = Values(field);
        if (field == "Tools:MaxRisk")
        {
            stored = new TenantSettings { Tools = new ToolPolicy { MaxRisk = ToolRisk.StateChanging } };
        }

        var lowered = Deployment(o =>
        {
            o.Limits.Ceiling.MaxSteps = 50;
            o.Tools.Allowed = ["find_order"];
            o.Tools.MaxRisk = ToolRisk.ReadOnly;
            o.Telemetry.CaptureContent = false;
            o.Sandbox.MinimumIsolation = SandboxIsolation.VirtualMachine;
            o.Sandbox.Limits.WallClock = TimeSpan.FromSeconds(10);
            o.Sandbox.Limits.MemoryBytes = 32L * 1024 * 1024;
            o.Sandbox.AllowedDestinations = ["pypi.org:443"];
            o.Tools.HostedTools = [HostedToolKind.WebSearch];
        });
        var (settings, clamped) = SettingsNarrowing.Narrow(stored, lowered);
        clamped.Should().Contain(c => c.StartsWith(field, StringComparison.Ordinal), $"the stored {field} is wider than the lowered deployment value");
        SettingsNarrowing.Check(settings, lowered).Should().BeEmpty("what is clamped is within the deployment");
        switch (field)
        {
            case "LimitCeiling:MaxSteps":
                settings.LimitCeiling!.MaxSteps.Should().Be(50);
                break;
            case "Tools:MaxRisk":
                settings.Tools.MaxRisk.Should().Be(ToolRisk.ReadOnly);
                break;
            case "Tools:Allowed":
                settings.Tools.Allowed.Should().Equal("find_order");
                break;
            case "CaptureContent":
                settings.CaptureContent.Should().BeFalse();
                break;
            case "Sandbox:MinimumIsolation":
                settings.Sandbox.MinimumIsolation.Should().Be(SandboxIsolation.VirtualMachine);
                break;
            case "Tools:HostedTools":
                settings.Tools.HostedTools.Should().Equal(HostedToolKind.WebSearch);
                break;
            case "Sandbox:Limits":
                (settings.Sandbox.Limits!.WallClock, settings.Sandbox.Limits.MemoryBytes).Should().Be((TimeSpan.FromSeconds(10), 32L * 1024 * 1024));
                break;
            default:
                settings.Sandbox.NetworkDestinations.Should().Equal(Pypi);
                break;
        }
    }

    [Fact]
    public void Settings_left_unset_take_the_deployments_values_and_report_nothing()
    {
        var (settings, clamped) = SettingsNarrowing.Narrow(null, Deployment());
        clamped.Should().BeEmpty();
        settings.LimitCeiling.Should().Be(RunLimits.FromOptions(new LimitsOptions().Ceiling));
        settings.Tools.Should().Be(new ToolPolicy { Allowed = ["find_order", "refund_order"], MaxRisk = ToolRisk.StateChanging });
        settings.CaptureContent.Should().BeFalse("capture is on only when both are");
        settings.Sandbox.Should().Be(new SandboxPolicy { MinimumIsolation = SandboxIsolation.UserSpaceKernel, Limits = SandboxLimits.Default, NetworkDestinations = [Pypi, Files] });
        SettingsNarrowing.Check(new TenantSettings(), Deployment()).Should().BeEmpty();
    }

    [Fact]
    public void A_tenants_list_where_the_deployment_permits_every_tool_is_its_own_and_an_unset_cost_ceiling_is_not_wider()
    {
        var open = Deployment(o => { o.Tools.Allowed = null; o.Limits.Ceiling.MaxCost = 10m; });
        var settings = Allowed("anything") with { LimitCeiling = RunLimits.FromOptions(new LimitsOptions().Ceiling) with { MaxCost = null } };
        SettingsNarrowing.Check(settings, open).Should().BeEmpty();
        var (effective, clamped) = SettingsNarrowing.Narrow(settings, open);
        clamped.Should().BeEmpty();
        effective.Tools.Allowed.Should().Equal("anything");
        effective.LimitCeiling!.MaxCost.Should().Be(10m, "the deployment's cost ceiling applies where the tenant sets none");
    }

    [Fact]
    public void Values_that_are_not_valid_are_refused_with_their_own_codes()
    {
        var invalid = new TenantSettings
        {
            LimitCeiling = RunLimits.Default with { MaxSteps = 0 },
            Tools = new ToolPolicy { MaxRisk = (ToolRisk)9 },
            Sandbox = new SandboxPolicy { MinimumIsolation = SandboxIsolation.None, Limits = SandboxLimits.Default with { Processes = 0 } },
        };
        SettingsNarrowing.Check(invalid, Deployment()).Select(e => (e.Code, e.Setting)).Should().BeEquivalentTo(
        [
            (AgentErrorCodes.LimitsInvalid, "LimitCeiling:MaxSteps"), (AgentErrorCodes.ConfigurationInvalid, "Tools:MaxRisk"),
            (AgentErrorCodes.ConfigurationInvalid, "Sandbox:MinimumIsolation"), (AgentErrorCodes.LimitsInvalid, "Sandbox:Limits:Processes"),
        ]);
        var (clamped, fields) = SettingsNarrowing.Narrow(invalid with { LimitCeiling = null, Sandbox = new SandboxPolicy { MinimumIsolation = (SandboxIsolation)9 } }, Deployment());
        (clamped.Tools.MaxRisk, clamped.Sandbox.MinimumIsolation).Should().Be((ToolRisk.StateChanging, SandboxIsolation.UserSpaceKernel));
        fields.Should().BeEquivalentTo("Tools:MaxRisk", "Sandbox:MinimumIsolation");
    }

    [Fact]
    public void The_fields_that_changed_are_named_and_their_values_are_not()
    {
        var before = new TenantSettings { CaptureContent = true };
        var after = new TenantSettings { LimitCeiling = RunLimits.Default, Tools = new ToolPolicy { MaxRisk = ToolRisk.ReadOnly }, Sandbox = Minimum(SandboxIsolation.VirtualMachine).Sandbox };
        SettingsNarrowing.ChangedFields(before, after).Should().Equal("LimitCeiling", "Tools", "CaptureContent", "Sandbox");
        SettingsNarrowing.ChangedFields(null, new TenantSettings()).Should().BeEmpty();
    }

    private static TenantSettings Allowed(params string[] tools) => new() { Tools = new ToolPolicy { Allowed = tools } };

    private static TenantSettings Hosted(params HostedToolKind[] kinds) => new() { Tools = new ToolPolicy { HostedTools = kinds } };

    private static TenantSettings Minimum(SandboxIsolation level) => new() { Sandbox = new SandboxPolicy { MinimumIsolation = level } };

    private static TenantSettings Limits(SandboxLimits limits) => new() { Sandbox = new SandboxPolicy { Limits = limits } };

    private static TenantSettings Destinations(params SandboxDestination[] destinations) => new() { Sandbox = new SandboxPolicy { NetworkDestinations = destinations } };
}
