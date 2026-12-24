using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Sandbox;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing.Sandbox;
using static Prism.Agents.Tests.Sandboxes.Sandboxes;

namespace Prism.Agents.Tests.Sandboxes;

/// <summary>WP-6.1: the isolation levels are ordered, a provider at a higher level satisfies a lower minimum, a tenant's stricter minimum wins,
/// an agent cannot lower the deployment's, and without a provider no code runs; there is no fallback (design 10, sections 1 and 2; SBX-1,
/// SBX-2, SBX-11).</summary>
[Trait("Category", "Unit")]
public sealed class SandboxPolicyTests
{
    [Fact]
    public void The_levels_are_ordered_and_a_higher_level_satisfies_a_lower_minimum()
    {
        Enum.GetValues<SandboxIsolation>().Should().Equal(SandboxIsolation.None, SandboxIsolation.SharedKernel, SandboxIsolation.UserSpaceKernel, SandboxIsolation.VirtualMachine);
        SandboxIsolation.VirtualMachine.Satisfies(SandboxIsolation.UserSpaceKernel).Should().BeTrue();
        SandboxIsolation.UserSpaceKernel.Satisfies(SandboxIsolation.UserSpaceKernel).Should().BeTrue();
        SandboxIsolation.SharedKernel.Satisfies(SandboxIsolation.UserSpaceKernel).Should().BeFalse();
        SandboxIsolation.None.Satisfies(SandboxIsolation.SharedKernel).Should().BeFalse();
        SandboxIsolationLevels.Max(SandboxIsolation.SharedKernel, SandboxIsolation.VirtualMachine).Should().Be(SandboxIsolation.VirtualMachine);
    }

    [Fact]
    public async Task A_provider_at_a_higher_level_satisfies_a_lower_minimum_and_one_below_it_is_passed_over()
    {
        var shared = new FakeSandboxProvider(SandboxIsolation.SharedKernel, "shared");
        var vm = new FakeSandboxProvider(SandboxIsolation.VirtualMachine, "vm");
        var (services, policy) = Create(o => o.Sandbox.MinimumIsolation = SandboxIsolation.UserSpaceKernel, null, shared, vm);
        await using var _ = services;
        var plan = await policy.Sandbox.PlanAsync(Request(), Ct);
        (plan.Provider, plan.ProbedIsolation, plan.Spec.MinimumIsolation).Should().Be((vm, SandboxIsolation.VirtualMachine, SandboxIsolation.UserSpaceKernel));
        await using var acquired = (await policy.Sandbox.AcquireAsync(Request(), Ct)).Sandbox;
        acquired.Isolation.Should().Be(SandboxIsolation.VirtualMachine);
        shared.Acquired.Should().BeEmpty("no code runs below the minimum");
    }

    [Fact]
    public async Task A_tenants_stricter_minimum_wins_and_a_lower_one_is_refused_when_written()
    {
        var gvisor = new FakeSandboxProvider(SandboxIsolation.UserSpaceKernel);
        var (services, policy) = Create(o => o.Sandbox.MinimumIsolation = SandboxIsolation.SharedKernel, null, gvisor);
        await using var _ = services;
        var admin = services.GetRequiredService<ITenantAdministration>();
        var caller = new System.Security.Claims.ClaimsPrincipal();
        await admin.CreateAsync(caller, Acme, new NewTenant { CreatedAt = DateTimeOffset.UnixEpoch }, Ct);
        await admin.UpdateSettingsAsync(caller, Acme, new TenantSettings { Sandbox = new SandboxPolicy { MinimumIsolation = SandboxIsolation.VirtualMachine } }, 0, Ct);
        var refused = () => policy.Sandbox.PlanAsync(Request(), Ct).AsTask();
        var error = (await refused.Should().ThrowAsync<AgentException>()).Which.Error;
        error.Code.Should().Be(AgentErrorCodes.SandboxIsolationTooLow);
        error.Message.Should().Contain("VirtualMachine").And.Contain("UserSpaceKernel");
        (await policy.Sandbox.PlanAsync(Request(new TenantId("globex")), Ct)).Spec.MinimumIsolation.Should().Be(SandboxIsolation.SharedKernel, "another tenant has the deployment's");

        var (strict, _) = Create(o => o.Sandbox.MinimumIsolation = SandboxIsolation.UserSpaceKernel, null, gvisor);
        await using var __ = strict;
        var strictAdmin = strict.GetRequiredService<ITenantAdministration>();
        await strictAdmin.CreateAsync(caller, Acme, new NewTenant { CreatedAt = DateTimeOffset.UnixEpoch }, Ct);
        var lower = () => strictAdmin.UpdateSettingsAsync(caller, Acme, new TenantSettings { Sandbox = new SandboxPolicy { MinimumIsolation = SandboxIsolation.SharedKernel } }, 0, Ct).AsTask();
        (await lower.Should().ThrowAsync<AgentException>()).Which.Error.Code.Should().Be(AgentErrorCodes.SettingsExceedsDeployment);
    }

    [Fact]
    public async Task An_agent_cannot_lower_the_deployments_minimum_limits_or_destinations()
    {
        var provider = new FakeSandboxProvider(SandboxIsolation.UserSpaceKernel);
        var (services, policy) = Create(o =>
        {
            o.Sandbox.MinimumIsolation = SandboxIsolation.UserSpaceKernel;
            o.Sandbox.Limits.WallClock = TimeSpan.FromSeconds(30);
        }, null, provider);
        await using var _ = services;
        var loose = new SandboxPolicy
        {
            MinimumIsolation = SandboxIsolation.SharedKernel,
            Limits = SandboxLimits.Default with { WallClock = TimeSpan.FromMinutes(10), MemoryBytes = 64L * 1024 * 1024 },
            NetworkDestinations = [new SandboxDestination("pypi.org", 443)],
        };
        var plan = await policy.Sandbox.PlanAsync(Request(agent: loose), Ct);
        plan.Spec.MinimumIsolation.Should().Be(SandboxIsolation.UserSpaceKernel, "an agent may raise the minimum and never lower it");
        (plan.Spec.Limits.WallClock, plan.Spec.Limits.MemoryBytes).Should().Be((TimeSpan.FromSeconds(30), 64L * 1024 * 1024), "an agent may lower a limit and never raise one");
        plan.Spec.Network.IsClosed.Should().BeTrue("a destination the deployment does not allow is dropped");
        (await policy.Sandbox.PlanAsync(Request(agent: new SandboxPolicy { MinimumIsolation = SandboxIsolation.VirtualMachine }), Ct).AsTask().ContinueWith(t => t.Exception?.InnerException, Ct))
            .Should().BeOfType<AgentException>().Which.Error.Code.Should().Be(AgentErrorCodes.SandboxIsolationTooLow);
    }

    [Fact]
    public async Task Without_a_provider_no_code_runs_and_there_is_no_fallback()
    {
        var (services, policy) = Create();
        await using var _ = services;
        policy.Sandbox.HasProviders.Should().BeFalse();
        var acquire = () => policy.Sandbox.AcquireAsync(Request(), Ct).AsTask();
        var error = (await acquire.Should().ThrowAsync<AgentException>()).Which.Error;
        error.Code.Should().Be(AgentErrorCodes.SandboxUnavailable);
        error.Message.Should().Contain("SBX-11").And.Contain("AddContainerSandbox");
        (await policy.Sandbox.CheckAgentAsync(CodeAgent(), Ct)).Should().ContainSingle().Which.Code.Should().Be(AgentErrorCodes.SandboxUnavailable);
        (await policy.Sandbox.CheckAgentAsync(Definition.Agents.Support().Build(), Ct)).Should().BeEmpty("an agent with no code tool needs no provider");
    }

    [Fact]
    public async Task The_configured_provider_is_the_only_one_used_and_an_unknown_language_is_refused()
    {
        var other = new FakeSandboxProvider(SandboxIsolation.VirtualMachine, "other");
        var (services, policy) = Create(o => o.Sandbox.Provider = "container", null, other);
        await using var _ = services;
        var plan = () => policy.Sandbox.PlanAsync(Request(), Ct).AsTask();
        (await plan.Should().ThrowAsync<AgentException>()).Which.Error.Message.Should().Contain("'container'");
        (await policy.Sandbox.CheckAgentAsync(CodeAgent(), Ct)).Should().ContainSingle().Which.Message.Should().Contain("Prism:Agents:Sandbox:Provider");

        var (any, anyPolicy) = Create(null, null, other);
        await using var __ = any;
        var python = () => anyPolicy.Sandbox.PlanAsync(Request() with { Language = "python" }, Ct).AsTask();
        (await python.Should().ThrowAsync<AgentException>()).Which.Error.Message.Should().Contain("'python'");
    }

    [Fact]
    public async Task Destinations_need_a_provider_that_enforces_a_list()
    {
        var closedOnly = new FakeSandboxProvider(SandboxIsolation.UserSpaceKernel, capabilities: SandboxCapabilities.FileInput);
        var (services, policy) = Create(o => o.Sandbox.AllowedDestinations = ["pypi.org:443"], null, closedOnly);
        await using var _ = services;
        var plan = () => policy.Sandbox.PlanAsync(Request(), Ct).AsTask();
        var error = (await plan.Should().ThrowAsync<AgentException>()).Which.Error;
        (error.Code, error.Metadata!["capability"]).Should().Be((AgentErrorCodes.SandboxControlUnavailable, "NetworkAllowList"));
        (await policy.Sandbox.PlanAsync(Request(agent: new SandboxPolicy { NetworkDestinations = [] }), Ct)).Spec.Network.Should().Be(SandboxNetwork.None,
            "an agent that allows no destination needs no list");
    }

    [Fact]
    public async Task A_sandbox_established_below_the_minimum_is_refused_and_released()
    {
        var lying = new FakeSandboxProvider(SandboxIsolation.UserSpaceKernel) { EstablishedIsolation = SandboxIsolation.SharedKernel };
        var (services, policy) = Create(o => o.Sandbox.MinimumIsolation = SandboxIsolation.UserSpaceKernel, null, lying);
        await using var _ = services;
        var acquire = () => policy.Sandbox.AcquireAsync(Request(), Ct).AsTask();
        // The fake refuses itself below the minimum; one that does not is refused by the evaluator, which checks every sandbox (SBX-3).
        await acquire.Should().ThrowAsync<Exception>();
        var unchecked_ = new UncheckedProvider(lying);
        var (services2, policy2) = Create(o => o.Sandbox.MinimumIsolation = SandboxIsolation.UserSpaceKernel, null, unchecked_);
        await using var __ = services2;
        var error = (await ((Func<Task>)(() => policy2.Sandbox.AcquireAsync(Request(), Ct).AsTask())).Should().ThrowAsync<AgentException>()).Which.Error;
        (error.Code, error.Metadata!["available"]).Should().Be((AgentErrorCodes.SandboxIsolationTooLow, "SharedKernel"));
        unchecked_.Released.Should().Be(1, "the sandbox below the minimum is disposed of");
    }

    [Fact]
    public void The_default_minimum_is_a_user_space_kernel_with_tenants_and_a_shared_kernel_for_one()
    {
        var options = new PrismAgentsOptions();
        options.Sandbox.EffectiveMinimum(options.Tenancy).Should().Be(SandboxIsolation.UserSpaceKernel);
        options.Tenancy.SingleTenant();
        options.Sandbox.EffectiveMinimum(options.Tenancy).Should().Be(SandboxIsolation.SharedKernel);
        options.Sandbox.MinimumIsolation = SandboxIsolation.VirtualMachine;
        options.Sandbox.EffectiveMinimum(options.Tenancy).Should().Be(SandboxIsolation.VirtualMachine);
    }

    [Fact]
    public void The_policy_binds_from_configuration()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Agents:Sandbox:Provider"] = "container",
            ["Prism:Agents:Sandbox:MinimumIsolation"] = "VirtualMachine",
            ["Prism:Agents:Sandbox:Limits:MemoryBytes"] = "1048576",
            ["Prism:Agents:Sandbox:AllowedDestinations:0"] = "pypi.org:443",
            ["Prism:Agents:Tools:Allowed:0"] = "find_order",
            ["Prism:Agents:Tools:MaxRisk"] = "StateChanging",
            ["Prism:Agents:Telemetry:CaptureContent"] = "true",
            ["Prism:Agents:Secrets:MaxAge"] = "00:01:00",
            ["Prism:Agents:Tenancy:SettingsCacheExpiry"] = "00:00:05",
        }).Build();
        var services = new ServiceCollection();
        services.AddPrismAgents(configuration);
        var options = services.BuildServiceProvider().GetRequiredService<IOptions<PrismAgentsOptions>>().Value;
        (options.Sandbox.Provider, options.Sandbox.MinimumIsolation, options.Sandbox.Limits.MemoryBytes).Should().Be(("container", SandboxIsolation.VirtualMachine, 1048576L));
        options.Sandbox.AllowedDestinations.Should().Equal("pypi.org:443");
        options.Tools.Allowed.Should().Equal("find_order");
        (options.Tools.MaxRisk, options.Telemetry.CaptureContent, options.Secrets.MaxAge, options.Tenancy.SettingsCacheExpiry)
            .Should().Be((Tools.ToolRisk.StateChanging, true, TimeSpan.FromMinutes(1), TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void A_destination_is_a_host_and_a_port()
    {
        SandboxDestination.TryParse("PyPI.org:443", out var pypi).Should().BeTrue();
        (pypi!.Host, pypi.Port, pypi.ToString()).Should().Be(("pypi.org", 443, "pypi.org:443"));
        SandboxDestination.TryParse("[::1]:8080", out var v6).Should().BeTrue();
        v6!.ToString().Should().Be("[::1]:8080");
        foreach (var bad in new[] { null, "", "pypi.org", ":443", "pypi.org:0", "pypi.org:70000", "user@host:22", "a b:1" })
        {
            SandboxDestination.TryParse(bad, out _).Should().BeFalse(bad);
        }

        new SandboxDestination("A.example", 1).Should().Be(new SandboxDestination("a.example", 1));
    }

    [Fact]
    public void An_agents_sandbox_policy_is_part_of_its_configuration_hash_and_one_without_hashes_as_before()
    {
        var plain = Prism.Agents.Definition.AgentConfigurationHasher.ComputeHash(Definition.Agents.Support().Build());
        var empty = Prism.Agents.Definition.AgentConfigurationHasher.ComputeHash(Definition.Agents.Support().WithSandbox(new SandboxPolicy()).Build());
        var strict = new SandboxPolicy { MinimumIsolation = SandboxIsolation.VirtualMachine, Limits = SandboxLimits.Default, NetworkDestinations = [new("b.example", 1), new("a.example", 2)] };
        var full = Prism.Agents.Definition.AgentConfigurationHasher.ComputeHash(Definition.Agents.Support().WithSandbox(strict).Build());
        var reordered = Prism.Agents.Definition.AgentConfigurationHasher.ComputeHash(Definition.Agents.Support()
            .WithSandbox(strict with { NetworkDestinations = [new("a.example", 2), new("b.example", 1)] }).Build());
        new[] { plain, empty, full }.Should().OnlyHaveUniqueItems("a policy changes what the agent may do");
        reordered.Should().Be(full, "destinations are a set");
        var form = Prism.Agents.Definition.AgentConfigurationHasher.CanonicalForm(Definition.Agents.Support().WithSandbox(strict).Build());
        form.GetProperty("sandbox").GetProperty("minimum_isolation").GetString().Should().Be("VirtualMachine");
        Prism.Agents.Definition.AgentConfigurationHasher.CanonicalForm(Definition.Agents.Support().Build()).TryGetProperty("sandbox", out _).Should().BeFalse();
    }

    // A provider that hands out whatever its inner provider's sandbox reports, with no check of its own.
    private sealed class UncheckedProvider(FakeSandboxProvider inner) : ISandboxProvider
    {
        public int Released { get; private set; }

        public SandboxProviderDescriptor Descriptor => inner.Descriptor;

        public ValueTask<SandboxIsolation> ProbeIsolationAsync(CancellationToken ct) => inner.ProbeIsolationAsync(ct);

        public ValueTask<ISandbox> AcquireAsync(SandboxSpec spec, CancellationToken ct)
        {
            var sandbox = Substitute.For<ISandbox>();
            sandbox.Isolation.Returns(inner.EstablishedIsolation ?? inner.ProbedIsolation);
            sandbox.DisposeAsync().Returns(_ =>
            {
                Released++;
                return ValueTask.CompletedTask;
            });
            return ValueTask.FromResult(sandbox);
        }

        public ValueTask<SandboxHealth> CheckHealthAsync(CancellationToken ct) => inner.CheckHealthAsync(ct);
    }
}
