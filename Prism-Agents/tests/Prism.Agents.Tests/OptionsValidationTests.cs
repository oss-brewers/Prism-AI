using Microsoft.Extensions.Options;
using Prism.Agents.Configuration;

namespace Prism.Agents.Tests;

/// <summary>WP-0.3: every option is validated at start-up, with an error that names the key and the fix, and every failure is reported
/// at once (design 01, section 7; EXT-3).</summary>
[Trait("Category", "Unit")]
public sealed class OptionsValidationTests
{
    public static TheoryData<string, Action<PrismAgentsOptions>, string, string> Invalid => new()
    {
        { "Prism:Agents:Tenancy:Mode", o => o.Tenancy.Mode = (TenancyMode)9, "configuration.invalid", "Set it to Resolver" },
        { "Prism:Agents:Tenancy:DefaultTenant", o => o.Tenancy.DefaultTenant = "a b", "configuration.invalid", "at most 128 letters" },
        { "Prism:Agents:Tenancy:DefaultTenant", o => o.Tenancy.DefaultTenant = "", "configuration.invalid", "such as 'default'" },
        { "Prism:Agents:Tenancy:DeletionGrace", o => o.Tenancy.DeletionGrace = TimeSpan.FromDays(-1), "configuration.invalid", "zero or more" },
        { "Prism:Agents:Tenancy:DeletionDeadline", o => o.Tenancy.DeletionDeadline = TimeSpan.FromDays(7), "configuration.invalid", "longer than the grace period" },
        { "Prism:Agents:Tenancy:DeletionDeadline", o => { o.Tenancy.DeletionGrace = TimeSpan.Zero; o.Tenancy.DeletionDeadline = TimeSpan.Zero; }, "configuration.invalid", "longer than the grace period" },
        { "Prism:Agents:Tenancy", o => o.Tenancy = null!, "configuration.invalid", "give the section its settings" },
        { "Prism:Agents:Limits", o => o.Limits = null!, "configuration.invalid", "give the section its settings" },
        { "Prism:Agents:Limits:Ceiling", o => o.Limits.Ceiling = null!, "configuration.invalid", "give every limit a ceiling" },
        { "Prism:Agents:Limits:MaxSteps", o => o.Limits.MaxSteps = 0, "limits.invalid", "no limit can be removed" },
        { "Prism:Agents:Limits:MaxTokens", o => o.Limits.MaxTokens = -1, "limits.invalid", "Set it above zero" },
        { "Prism:Agents:Limits:MaxCost", o => o.Limits.MaxCost = 0m, "limits.invalid", "leave it unset for no cost budget" },
        { "Prism:Agents:Limits:MaxActiveTime", o => o.Limits.MaxActiveTime = TimeSpan.Zero, "limits.invalid", "Set it above zero" },
        { "Prism:Agents:Limits:MaxActiveTime", o => o.Limits.MaxActiveTime = TimeSpan.MaxValue, "limits.invalid", "Set it above zero" },
        { "Prism:Agents:Limits:MaxToolCallsPerStep", o => o.Limits.MaxToolCallsPerStep = 0, "limits.invalid", "Set it above zero" },
        { "Prism:Agents:Limits:MaxParallelToolCalls", o => o.Limits.MaxParallelToolCalls = 0, "limits.invalid", "Set it above zero" },
        { "Prism:Agents:Limits:MaxDepth", o => o.Limits.MaxDepth = 0, "limits.invalid", "Set it above zero" },
        { "Prism:Agents:Limits:MaxAgents", o => o.Limits.MaxAgents = 0, "limits.invalid", "Set it above zero" },
        { "Prism:Agents:Limits:RepeatedCallLimit", o => o.Limits.RepeatedCallLimit = 0, "limits.invalid", "Set it above zero" },
        { "Prism:Agents:Limits:MaxOutputRepairs", o => o.Limits.MaxOutputRepairs = -2, "limits.invalid", "Set it above zero" },
        { "Prism:Agents:Limits:Ceiling:MaxSteps", o => o.Limits.Ceiling.MaxSteps = -5, "limits.invalid", "Set it above zero" },
        { "Prism:Agents:Limits:MaxSteps", o => o.Limits.MaxSteps = 500, "limits.above_ceiling", "Lower it to at most 200, or raise Prism:Agents:Limits:Ceiling:MaxSteps on purpose." },
        { "Prism:Agents:Limits:MaxActiveTime", o => o.Limits.MaxActiveTime = TimeSpan.FromHours(2), "limits.above_ceiling", "Lower it to at most 01:00:00" },
        { "Prism:Agents:Limits:MaxCost", o => { o.Limits.Ceiling.MaxCost = 5m; o.Limits.MaxCost = 10m; }, "limits.above_ceiling", "Lower it to at most 5" },
        { "Prism:Agents:Tenancy:SettingsCacheExpiry", o => o.Tenancy.SettingsCacheExpiry = TimeSpan.Zero, "configuration.invalid", "such as 00:00:30" },
        { "Prism:Agents:Tools", o => o.Tools = null!, "configuration.invalid", "give the section its settings" },
        { "Prism:Agents:Tools:MaxRisk", o => o.Tools.MaxRisk = (Tools.ToolRisk)9, "configuration.invalid", "ReadOnly, StateChanging or Destructive" },
        { "Prism:Agents:Tools:DefaultTimeout", o => o.Tools.DefaultTimeout = TimeSpan.Zero, "configuration.invalid", "Set it above zero and at most 01:00:00" },
        { "Prism:Agents:Tools:DefaultTimeout", o => o.Tools.DefaultTimeout = TimeSpan.FromHours(2), "configuration.invalid", "Set it above zero and at most 01:00:00" },
        { "Prism:Agents:Tools:Allowed", o => o.Tools.Allowed = ["find_order", " "], "configuration.invalid", "Name each tool" },
        { "Prism:Agents:Tools:HostedTools", o => o.Tools.HostedTools = [(Prism.Agents.Tools.HostedToolKind)9], "configuration.invalid", "Use CodeInterpreter, WebSearch, McpServer" },
        { "Prism:Agents:Tools:HostedTools", o => o.Tools.HostedTools = null!, "configuration.invalid", "Leave it empty" },
        { "Prism:Agents:Sandbox", o => o.Sandbox = null!, "configuration.invalid", "give the section its settings" },
        { "Prism:Agents:Sandbox:Limits", o => o.Sandbox.Limits = null!, "configuration.invalid", "give the section its settings" },
        { "Prism:Agents:Sandbox:MinimumIsolation", o => o.Sandbox.MinimumIsolation = Sandbox.SandboxIsolation.None, "configuration.invalid", "or leave it unset" },
        { "Prism:Agents:Sandbox:MinimumIsolation", o => o.Sandbox.MinimumIsolation = (Sandbox.SandboxIsolation)7, "configuration.invalid", "SharedKernel, UserSpaceKernel or VirtualMachine" },
        { "Prism:Agents:Sandbox:Limits:MemoryBytes", o => o.Sandbox.Limits.MemoryBytes = 0, "configuration.invalid", "no limit can be removed" },
        { "Prism:Agents:Sandbox:Limits:WallClock", o => o.Sandbox.Limits.WallClock = TimeSpan.Zero, "configuration.invalid", "Set it above zero" },
        { "Prism:Agents:Sandbox:AllowedDestinations:1", o => o.Sandbox.AllowedDestinations = ["pypi.org:443", "pypi.org"], "configuration.invalid", "such as 'pypi.org:443'" },
        { "Prism:Agents:Sandbox:IdleLimit", o => o.Sandbox.IdleLimit = TimeSpan.Zero, "configuration.invalid", "such as 00:10:00" },
        { "Prism:Agents:Secrets", o => o.Secrets = null!, "configuration.invalid", "give the section its settings" },
        { "Prism:Agents:Secrets:MaxAge", o => o.Secrets.MaxAge = TimeSpan.Zero, "configuration.invalid", "SEC-12" },
        { "Prism:Agents:Secrets:MaxAge", o => o.Secrets.MaxAge = TimeSpan.FromDays(2), "configuration.invalid", "at most 1.00:00:00" },
    };

    [Theory]
    [MemberData(nameof(Invalid))]
    public void Every_option_rejects_each_invalid_value_with_the_key_and_the_fix(string key, Action<PrismAgentsOptions> change, string code, string fix)
    {
        var options = new PrismAgentsOptions();
        change(options);
        var errors = PrismAgentsOptionsValidator.Collect(options);
        errors.Should().ContainSingle(e => e.Setting == key).Which.Should().Match<ConfigurationError>(e => e.Code == code && e.Fix.Contains(fix) && e.Message.Length > 0);
    }

    [Fact]
    public void Every_failure_is_reported_at_once_not_the_first_only()
    {
        var options = new PrismAgentsOptions();
        options.Tenancy.DefaultTenant = "bad tenant";
        options.Tenancy.DeletionGrace = TimeSpan.FromDays(-1);
        options.Limits.MaxSteps = 0;
        options.Limits.MaxTokens = 9_000_000;
        options.Limits.Ceiling.MaxDepth = 0;
        var errors = PrismAgentsOptionsValidator.Collect(options);
        errors.Select(e => e.Setting).Should().BeEquivalentTo(
            "Prism:Agents:Tenancy:DefaultTenant", "Prism:Agents:Tenancy:DeletionGrace", "Prism:Agents:Limits:MaxSteps",
            "Prism:Agents:Limits:Ceiling:MaxDepth", "Prism:Agents:Limits:MaxTokens");
        var result = new PrismAgentsOptionsValidator().Validate(Options.DefaultName, options);
        result.Failed.Should().BeTrue();
        result.Failures.Should().HaveCount(5).And.Contain(f => f.StartsWith("Prism:Agents:Limits:MaxTokens: The limit is 9000000, above its ceiling of 2000000", StringComparison.Ordinal));
    }

    [Fact]
    public void A_limit_that_is_itself_invalid_is_not_also_reported_above_its_ceiling()
    {
        var options = new PrismAgentsOptions();
        options.Limits.Ceiling.MaxSteps = 0;
        PrismAgentsOptionsValidator.Collect(options).Should().ContainSingle().Which.Setting.Should().Be("Prism:Agents:Limits:Ceiling:MaxSteps");
    }

    [Fact]
    public void A_valid_minimal_configuration_passes()
    {
        PrismAgentsOptionsValidator.Collect(new PrismAgentsOptions()).Should().BeEmpty();
        new PrismAgentsOptionsValidator().Validate(null, new PrismAgentsOptions()).Succeeded.Should().BeTrue();
        var single = new PrismAgentsOptions();
        single.Tenancy.SingleTenant("acme");
        single.Limits.MaxCost = 1.5m;
        PrismAgentsOptionsValidator.Collect(single).Should().BeEmpty();
    }

    [Fact]
    public void Each_section_has_a_validator_of_its_own()
    {
        new TenancyOptionsValidator().Validate(null, new TenancyOptions { DefaultTenant = "x/y" }).Failures.Should().ContainSingle()
            .Which.Should().StartWith("Prism:Agents:Tenancy:DefaultTenant: The tenant is 'x/y'. A tenant id has only letters");
        new LimitsOptionsValidator().Validate(null, new LimitsOptions { MaxDepth = 9 }).Failures.Should().ContainSingle()
            .Which.Should().StartWith("Prism:Agents:Limits:MaxDepth: The limit is 9, above its ceiling of 5");
        new TenancyOptionsValidator().Validate(null, new TenancyOptions()).Succeeded.Should().BeTrue();
        var noOptions = () => PrismAgentsOptionsValidator.Collect(null!);
        noOptions.Should().Throw<ArgumentNullException>();
    }
}
