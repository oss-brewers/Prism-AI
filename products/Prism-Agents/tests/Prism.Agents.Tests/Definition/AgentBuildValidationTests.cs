using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents.Definition;
using Prism.Agents.Sandbox;
using Prism.Agents.Tenancy;
using Prism.Agents.Testing.Sandbox;
using Prism.Agents.Tools;
using Prism.Gateway;

namespace Prism.Agents.Tests.Definition;

/// <summary>WP-1.1: every check of design 04, section 2.4, made when the agent is built, every error at once (EXT-3).</summary>
[Trait("Category", "Unit")]
public sealed class AgentBuildValidationTests
{
    public static TheoryData<string, string, string> Checks() => new()
    {
        { "a name that is not a valid identifier", AgentErrorCodes.ConfigurationInvalid, "Name" },
        { "no instructions", AgentErrorCodes.ConfigurationInvalid, "Instructions" },
        { "a model that is not a reference", AgentErrorCodes.ConfigurationInvalid, "Model" },
        { "a fallback that is not a reference", AgentErrorCodes.ConfigurationInvalid, "FallbackModels[0]" },
        { "a version with white space", AgentErrorCodes.ConfigurationInvalid, "Version" },
        { "a tool name that is not valid", AgentErrorCodes.ToolInvalid, "Tools[find order]" },
        { "two tools with one name", AgentErrorCodes.ToolInvalid, "Tools[find_order]" },
        { "a tool schema that is not an object", AgentErrorCodes.ToolInvalid, "Tools[lookup].ParameterSchema" },
        { "a tool with no declared risk", AgentErrorCodes.ToolRiskMissing, "Tools[lookup].Risk" },
        { "a tool with a risk that is not a class", AgentErrorCodes.ToolRiskMissing, "Tools[find_order].Risk" },
        { "a tool with no timeout", AgentErrorCodes.ToolInvalid, "Tools[find_order].Timeout" },
        { "a tool with no result limit", AgentErrorCodes.ToolInvalid, "Tools[find_order].MaxResultBytes" },
        { "a sandbox minimum that is no level", AgentErrorCodes.ConfigurationInvalid, "Sandbox.MinimumIsolation" },
        { "an approval rule with no approver", AgentErrorCodes.ApprovalRuleInvalid, "Approvals.Rules[0]" },
        { "an approval rule that covers no tool", AgentErrorCodes.ApprovalRuleInvalid, "Approvals.Rules[0]" },
        { "an approval rule that names an unknown tool", AgentErrorCodes.ApprovalRuleInvalid, "Approvals.Rules[0]" },
        { "an output type with no schema", AgentErrorCodes.ConfigurationInvalid, "Output.Schema" },
        { "a limit that is not positive", AgentErrorCodes.LimitsInvalid, "Limits:MaxSteps" },
    };

    [Theory]
    [MemberData(nameof(Checks))]
    public void Each_check_refuses_its_problem_naming_the_member_and_the_fix(string problem, string code, string member)
    {
        var builder = problem switch
        {
            "a name that is not a valid identifier" => new AgentBuilder("Support Agent").WithInstructions("Help.").UseModel("scripted/helper"),
            "no instructions" => new AgentBuilder("support").UseModel("scripted/helper"),
            "a model that is not a reference" => new AgentBuilder("support").WithInstructions("Help.").UseModel("helper"),
            "a fallback that is not a reference" => Agents.Support().WithFallback("nothing"),
            "a version with white space" => Agents.Support().WithVersion("v 1"),
            "a tool name that is not valid" => Agents.Support().AddTool(Agents.WithSchema("find order", """{"type":"object"}"""), ToolRisk.ReadOnly),
            "two tools with one name" => Agents.Support().AddTool(Agents.FindOrder, ToolRisk.ReadOnly).AddTool(Agents.FindOrder, ToolRisk.ReadOnly),
            "a tool schema that is not an object" => Agents.Support().AddTool(Agents.WithSchema("lookup", """{"type":"string"}"""), ToolRisk.ReadOnly),
            "a tool with no declared risk" => Agents.Support().AddTool(Agents.Declaring("lookup", null)),
            "a tool with a risk that is not a class" => Agents.Support().AddTool(Agents.FindOrder, (ToolRisk)7),
            "a tool with no timeout" => Agents.Support().AddTool(Agents.FindOrder, ToolRisk.ReadOnly, t => t.Timeout = TimeSpan.Zero),
            "a tool with no result limit" => Agents.Support().AddTool(Agents.FindOrder, ToolRisk.ReadOnly, t => t.MaxResultBytes = 0),
            "a sandbox minimum that is no level" => Agents.Support().WithSandbox(new SandboxPolicy { MinimumIsolation = SandboxIsolation.None }),
            "an approval rule with no approver" => Agents.Support().AddTool(Agents.FindOrder, ToolRisk.ReadOnly).RequireApproval(r => r.ForTool("find_order")),
            "an approval rule that covers no tool" => Agents.Support().RequireApproval(r => r.AssignTo("user:ana")),
            "an approval rule that names an unknown tool" => Agents.Support().RequireApproval(r => r.ForTool("refund_order").AssignTo("user:ana")),
            "an output type with no schema" => Agents.Support().WithOutput("answer", JsonElement.Parse("{}"), OutputMode.Native),
            _ => Agents.Support().WithLimits(l => l with { MaxSteps = 0 }),
        };

        var build = () => builder.Build();
        var errors = build.Should().Throw<AgentConfigurationException>().Which.Errors;
        errors.Should().ContainSingle(problem);
        var error = errors[0];
        (error.Code, error.Setting).Should().Be((code, member));
        error.Message.Should().NotBeNullOrWhiteSpace();
        error.Fix.Should().NotBeNullOrWhiteSpace();
        AgentErrorCatalogue.TryGet(error.Code, out _).Should().BeTrue("every refusal has a code of the catalogue");
    }

    [Fact]
    public void Every_error_is_reported_at_once()
    {
        var build = () => new AgentBuilder("Bad Name")
            .AddTool(Agents.Declaring("lookup", null))
            .AddTool(Agents.FindOrder, ToolRisk.ReadOnly, t => t.RequiresSandbox = true)
            .WithSandbox(new SandboxPolicy { MinimumIsolation = SandboxIsolation.None })
            .RequireApproval(r => r.ForTool("find_order"))
            .WithLimits(l => l with { MaxSteps = 0, MaxTokens = -1 })
            .Build();
        var exception = build.Should().Throw<AgentConfigurationException>().Which;
        exception.Errors.Select(e => e.Setting).Should().BeEquivalentTo(
            ["Model", "Name", "Instructions", "Tools[lookup].Risk", "Sandbox.MinimumIsolation", "Approvals.Rules[0]", "Limits:MaxSteps", "Limits:MaxTokens"]);
        exception.Message.Should().Contain("8 errors").And.Contain("Limits:MaxTokens");
    }

    [Fact]
    public void A_limit_above_the_ceiling_is_refused_and_one_equal_to_it_accepted()
    {
        var ceiling = RunLimits.FromOptions(new LimitsOptions().Ceiling);
        var above = Agents.Support().WithLimits(l => l with { MaxSteps = ceiling.MaxSteps + 1 }).Build();
        var equal = Agents.Support().WithLimits(l => l with { MaxSteps = ceiling.MaxSteps }).Build();
        AgentDefinitionValidator.Check(above, ceiling).Should().ContainSingle()
            .Which.Should().Match<ConfigurationError>(e => e.Code == AgentErrorCodes.LimitsAboveCeiling && e.Setting == "Limits:MaxSteps" && e.Fix.Contains("200"));
        AgentDefinitionValidator.Check(equal, ceiling).Should().BeEmpty();
        var costCeiling = ceiling with { MaxCost = 5m };
        AgentDefinitionValidator.Check(Agents.Support().Build(), costCeiling).Should().ContainSingle(e => e.Setting == "Limits:MaxCost", "a cost ceiling needs a cost budget under it");
    }

    [Fact]
    public async Task A_host_refuses_to_start_with_a_limit_above_the_deployments_ceiling()
    {
        using var host = Host(services => services.AddPrismAgents(o =>
        {
            o.Tenancy.SingleTenant();
            o.Limits.MaxSteps = 5;
            o.Limits.Ceiling.MaxSteps = 10;
        }).AddAgent("support", a => a.WithInstructions("Help.").UseModel("scripted/helper").WithLimits(l => l with { MaxSteps = 11 })));
        var start = () => host.StartAsync(TestContext.Current.CancellationToken);
        var exception = (await start.Should().ThrowAsync<AgentConfigurationException>()).Which;
        exception.Agent.Should().Be("support");
        exception.Errors.Should().ContainSingle().Which.Code.Should().Be(AgentErrorCodes.LimitsAboveCeiling);
    }

    [Fact]
    public async Task A_tool_that_needs_a_capability_the_model_lacks_is_refused_when_the_catalogue_is_known()
    {
        var catalogue = Catalogue(ModelCapabilities.Streaming);
        using var host = Host(services =>
        {
            services.AddSingleton(catalogue);
            services.AddPrismAgents(o => o.Tenancy.SingleTenant()).AddAgent("support", a => a.WithInstructions("Help.").UseModel("scripted/helper")
                .WithFallback("scripted/backup").AddTool(Agents.FindOrder, ToolRisk.ReadOnly));
        });
        var start = () => host.StartAsync(TestContext.Current.CancellationToken);
        var errors = (await start.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors;
        errors.Select(e => (e.Code, e.Setting)).Should().Equal((AgentErrorCodes.ModelCapabilityMissing, "Model"), (AgentErrorCodes.ModelCapabilityMissing, "FallbackModels[0]"));
        await catalogue.Received().ResolveAsync("default", Arg.Any<ModelTarget>(), Arg.Any<IReadOnlyList<ModelRef>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task A_multi_tenant_host_asks_the_catalogue_for_the_default_tenant_never_for_the_reserved_system_tenant()
    {
        // Prism Gateway refuses its reserved tenant $system (GW-TEN-1): a multi-tenant host checks its agents at start-up for the default tenant,
        // whose connections are the deployment's (found by WP-8.12's reference host, which stopped at start-up).
        var catalogue = Catalogue(ModelCapabilities.Streaming | ModelCapabilities.Tools);
        using var host = Host(services =>
        {
            services.AddSingleton(catalogue);
            services.AddPrismAgents().UseTenantResolver(TenantResolvers.FromClaim("tenant_id"))
                .AddAgent("support", a => a.WithInstructions("Help.").UseModel("scripted/helper").AddTool(Agents.FindOrder, ToolRisk.ReadOnly));
        });
        await host.StartAsync(TestContext.Current.CancellationToken);
        await catalogue.Received().ResolveAsync("default", Arg.Any<ModelTarget>(), Arg.Any<IReadOnlyList<ModelRef>>(), Arg.Any<CancellationToken>());
        await catalogue.DidNotReceive().ResolveAsync(Arg.Is<string>(t => t.StartsWith('$')), Arg.Any<ModelTarget>(), Arg.Any<IReadOnlyList<ModelRef>>(), Arg.Any<CancellationToken>());

        // A definition found through the system scope, as the declarative agents' start-up check finds each, is checked for the default tenant too.
        (await host.Services.GetRequiredService<IAgentCatalog>().FindAsync("support", null, TenantId.System, TestContext.Current.CancellationToken)).Should().NotBeNull();
        await catalogue.DidNotReceive().ResolveAsync(Arg.Is<string>(t => t.StartsWith('$')), Arg.Any<ModelTarget>(), Arg.Any<IReadOnlyList<ModelRef>>(), Arg.Any<CancellationToken>());
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_tool_that_needs_a_capability_is_deferred_when_no_catalogue_is_known()
    {
        using var host = Host(services => services.AddPrismAgents(o => o.Tenancy.SingleTenant())
            .AddAgent("support", a => a.WithInstructions("Help.").UseModel("scripted/helper").AddTool(Agents.FindOrder, ToolRisk.ReadOnly)));
        await host.StartAsync(TestContext.Current.CancellationToken);
        host.Services.GetRequiredService<IAgentCatalog>().Registered.Should().ContainSingle();
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task The_catalogue_refuses_an_unknown_model_native_output_without_support_and_a_cost_budget_without_a_price()
    {
        var plain = Catalogue(ModelCapabilities.Streaming | ModelCapabilities.Tools);
        var definition = Agents.Support().WithOutput("answer", JsonElement.Parse("""{"type":"object"}"""), OutputMode.Native).WithLimits(l => l with { MaxCost = 1m }).Build();
        var errors = await AgentDefinitionValidator.CheckModelsAsync(definition, plain, "default", TestContext.Current.CancellationToken);
        errors.Select(e => e.Code).Should().Equal(AgentErrorCodes.ModelCapabilityMissing, AgentErrorCodes.LimitsCostUnpriced);
        errors[0].Fix.Should().Contain("OutputMode.Validated");

        var unknown = Substitute.For<IModelCatalogue>();
        unknown.ResolveAsync(default!, default!, default!, default).ReturnsForAnyArgs<ValueTask<ResolvedRoute>>(_ => throw new ModelUnknownException("model.unknown", "No such model.", new ModelRef("scripted", "helper")));
        (await AgentDefinitionValidator.CheckModelsAsync(Agents.Support().Build(), unknown, "default", TestContext.Current.CancellationToken))
            .Should().ContainSingle().Which.Code.Should().Be(AgentErrorCodes.AgentModelUnknown);

        var forbidden = Substitute.For<IModelCatalogue>();
        forbidden.ResolveAsync(default!, default!, default!, default).ReturnsForAnyArgs<ValueTask<ResolvedRoute>>(_ => throw new ModelNotPermittedException("Not for you."));
        (await AgentDefinitionValidator.CheckModelsAsync(Agents.Support().Build(), forbidden, "default", TestContext.Current.CancellationToken))
            .Should().ContainSingle().Which.Code.Should().Be(AgentErrorCodes.PolicyNotPermitted);
    }

    [Fact]
    public async Task An_agent_with_code_execution_and_no_provider_is_refused_when_the_host_starts()
    {
        using var host = Host(services => services.AddPrismAgents(o => o.Tenancy.SingleTenant()).AddAgent("support", a => CodeAgent(a)));
        var start = () => host.StartAsync(TestContext.Current.CancellationToken);
        var error = (await start.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().ContainSingle().Which;
        (error.Code, error.Setting).Should().Be((AgentErrorCodes.SandboxUnavailable, "Tools[run_code]"));
        error.Message.Should().Contain("SBX-11");
        new AgentBuilder("support").WithInstructions("Help.").UseModel("scripted/helper").AddTool(Agents.FindOrder, ToolRisk.ReadOnly, t => t.RequiresSandbox = true)
            .Build().Tools.Should().ContainSingle("whether a provider exists is the host's check, not the builder's");
    }

    [Fact]
    public async Task An_agent_with_code_execution_and_no_provider_that_meets_its_policy_is_refused_with_both_levels_named()
    {
        // WP-6.1: a multi-tenant deployment needs a user-space kernel by default, and the provider gives a shared kernel.
        using var host = Host(services => services.AddSingleton<ISandboxProvider>(new FakeSandboxProvider(SandboxIsolation.SharedKernel, "container"))
            .AddPrismAgents(o => o.Tenancy.Mode = TenancyMode.Resolver).AddAgent("support", a => CodeAgent(a)));
        var start = () => host.StartAsync(TestContext.Current.CancellationToken);
        var error = (await start.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().ContainSingle().Which;
        (error.Code, error.Setting).Should().Be((AgentErrorCodes.SandboxIsolationTooLow, "Prism:Agents:Sandbox:MinimumIsolation"));
        error.Message.Should().Contain("UserSpaceKernel").And.Contain("SharedKernel").And.Contain("container");
        error.Fix.Should().Contain("runsc");
    }

    [Fact]
    public async Task An_agents_own_minimum_raises_the_deployments_and_is_named_when_no_provider_meets_it()
    {
        using var host = Host(services => services.AddSingleton<ISandboxProvider>(new FakeSandboxProvider(SandboxIsolation.UserSpaceKernel))
            .AddPrismAgents(o => o.Tenancy.SingleTenant()).AddAgent("support", a => CodeAgent(a).WithSandbox(new SandboxPolicy { MinimumIsolation = SandboxIsolation.VirtualMachine })));
        var start = () => host.StartAsync(TestContext.Current.CancellationToken);
        var error = (await start.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().ContainSingle().Which;
        (error.Code, error.Setting).Should().Be((AgentErrorCodes.SandboxIsolationTooLow, "Sandbox.MinimumIsolation"));
        error.Message.Should().Contain("VirtualMachine").And.Contain("UserSpaceKernel");
    }

    [Fact]
    public async Task An_agent_with_code_execution_starts_when_a_provider_meets_its_policy()
    {
        using var host = Host(services => services.AddSingleton<ISandboxProvider>(new FakeSandboxProvider(SandboxIsolation.SharedKernel))
            .AddSingleton<ISandboxProvider>(new FakeSandboxProvider(SandboxIsolation.UserSpaceKernel, "gvisor"))
            .AddPrismAgents(o => o.Tenancy.Mode = TenancyMode.Resolver).AddAgent("support", a => CodeAgent(a)));
        await host.StartAsync(TestContext.Current.CancellationToken);
        host.Services.GetRequiredService<IAgentCatalog>().Registered.Should().ContainSingle();
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private static AgentBuilder CodeAgent(AgentBuilder agent) =>
        agent.WithInstructions("Compute.").UseModel("scripted/helper").AddTool(Agents.WithSchema("run_code", """{"type":"object"}"""), ToolRisk.StateChanging, t => t.RequiresSandbox = true);

    internal static IModelCatalogue Catalogue(ModelCapabilities capabilities)
    {
        var catalogue = Substitute.For<IModelCatalogue>();
        catalogue.ResolveAsync(default!, default!, default!, default).ReturnsForAnyArgs(call =>
        {
            var target = ((ModelTarget.Model)call.ArgAt<ModelTarget>(1)).Reference;
            var models = new[] { target }.Concat(call.ArgAt<IReadOnlyList<ModelRef>>(2)).Select(m => new ModelDescriptor(m, ModelKind.Chat, capabilities)).ToList();
            return ValueTask.FromResult(new ResolvedRoute(models));
        });
        catalogue.EstimateCost(default!, default, default).ReturnsForAnyArgs((decimal?)null);
        return catalogue;
    }

    private static IHost Host(Action<IServiceCollection> configure)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = Environments.Development });
        builder.Services.AddSingleton(Substitute.For<IModelGateway>()); // a host with agents needs Prism Gateway (WP-1.4)
        configure(builder.Services);
        return builder.Build();
    }
}
