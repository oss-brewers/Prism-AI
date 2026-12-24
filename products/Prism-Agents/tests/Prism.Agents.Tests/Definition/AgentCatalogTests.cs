using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents.Definition;
using Prism.Agents.Tenancy;
using Prism.Agents.Tools;

namespace Prism.Agents.Tests.Definition;

/// <summary>WP-1.2: the catalogue (design 04, section 2.2): lookup by name and by version, several versions of one name, registrations before
/// sources, and a conflict that stops the start.</summary>
[Trait("Category", "Unit")]
public sealed class AgentCatalogTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Lookup_is_by_name_and_by_version_and_the_last_registration_is_current()
    {
        using var services = Services(b => b
            .AddAgent("support", a => a.WithVersion("1").WithInstructions("First.").UseModel("scripted/helper"))
            .AddAgent("support", a => a.WithVersion("2").WithInstructions("Second.").UseModel("scripted/helper"))
            .AddAgent(Agents.Support("billing").Build()));
        var catalog = services.GetRequiredService<IAgentCatalog>();
        catalog.Registered.Select(d => (d.Name, d.Version)).Should().BeEquivalentTo([("support", "1"), ("support", "2"), ("billing", AgentConfigurationHasher.VersionOf(Agents.Support("billing").Build()))]);
        (await catalog.FindAsync("support", null, TenantId.Default, Ct))!.Version.Should().Be("2");
        (await catalog.FindAsync("support", "1", TenantId.Default, Ct))!.Definition.Instructions.Should().Be("First.");
        (await catalog.FindAsync("billing", null, TenantId.Default, Ct))!.Version.Should().StartWith("h");
    }

    [Fact]
    public async Task An_unknown_name_or_version_is_not_found()
    {
        using var services = Services(b => b.AddAgent("support", a => a.WithVersion("1").WithInstructions("Help.").UseModel("scripted/helper")));
        var catalog = services.GetRequiredService<IAgentCatalog>();
        (await catalog.FindAsync("nobody", null, TenantId.Default, Ct)).Should().BeNull();
        (await catalog.FindAsync("support", "9", TenantId.Default, Ct)).Should().BeNull();
    }

    [Fact]
    public async Task A_registered_definition_wins_and_then_the_sources_in_order()
    {
        var first = new DictionarySource().Add(Agents.Support().WithVersion("s1").WithInstructions("From the first source.").Build());
        var second = new DictionarySource().Add(Agents.Support().WithVersion("s1").WithInstructions("From the second source.").Build())
            .Add(Agents.Support("billing").WithVersion("b1").Build());
        using var services = Services(b => b
            .AddAgent("support", a => a.WithVersion("1").WithInstructions("Registered.").UseModel("scripted/helper"))
            .AddAgentDefinitionSource(first)
            .AddAgentDefinitionSource(second));
        var catalog = services.GetRequiredService<IAgentCatalog>();
        (await catalog.FindAsync("support", null, TenantId.Default, Ct))!.Definition.Instructions.Should().Be("Registered.");
        first.Calls.Should().Be(0, "a registered definition is found before any source is asked");
        (await catalog.FindAsync("support", "s1", TenantId.Default, Ct))!.Definition.Instructions.Should().Be("From the first source.");
        (await catalog.FindAsync("billing", null, TenantId.Default, Ct))!.Version.Should().Be("b1");
        var calls = first.Calls;
        await catalog.FindAsync("support", "s1", TenantId.Default, Ct);
        first.Calls.Should().Be(calls, "a version found in a source is kept: a version never changes");
    }

    [Fact]
    public async Task A_source_that_supplies_an_invalid_definition_is_refused()
    {
        var source = new DictionarySource().Add(Agents.Support().WithVersion("1").Build() with { Instructions = "" });
        using var services = Services(b => b.AddAgentDefinitionSource(source));
        var find = () => services.GetRequiredService<IAgentCatalog>().FindAsync("support", "1", TenantId.Default, Ct).AsTask();
        var exception = (await find.Should().ThrowAsync<AgentConfigurationException>()).Which;
        exception.Agent.Should().Be("support");
        exception.Errors.Should().ContainSingle().Which.Setting.Should().Be("Instructions");
    }

    [Fact]
    public async Task Two_sources_that_define_one_name_and_version_with_different_hashes_fail_start_up()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = Environments.Development });
        builder.Services.AddPrismAgents(o => o.Tenancy.SingleTenant())
            .AddAgent("support", a => a.WithVersion("1").WithInstructions("One.").UseModel("scripted/helper"))
            .AddAgent(_ => Agents.Support().WithVersion("1").WithInstructions("Another.").Build());
        using var host = builder.Build();
        var start = () => host.StartAsync(Ct);
        var error = (await start.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().ContainSingle().Which;
        (error.Code, error.Setting).Should().Be((AgentErrorCodes.AgentVersionConflict, "Version"));
    }

    [Fact]
    public async Task The_same_definition_registered_twice_is_one_version()
    {
        var definition = Agents.Support().AddTool(Agents.FindOrder, ToolRisk.ReadOnly).Build();
        using var services = Services(b => b.AddAgent(definition).AddAgent(definition));
        var catalog = services.GetRequiredService<IAgentCatalog>();
        catalog.Registered.Should().ContainSingle();
        (await catalog.FindAsync("support", null, TenantId.Default, Ct))!.ConfigHash.Should().Be(AgentConfigurationHasher.ComputeHash(definition));
    }

    [Fact]
    public void Errors_of_several_agents_are_reported_together_each_with_its_agent()
    {
        using var services = Services(b => b
            .AddAgent("support", a => a.UseModel("scripted/helper"))
            .AddAgent("billing", a => a.WithInstructions("Help.")));
        var registered = () => services.GetRequiredService<IAgentCatalog>().Registered;
        var exception = registered.Should().Throw<AgentConfigurationException>().Which;
        exception.Agent.Should().BeNull();
        exception.Errors.Select(e => e.Setting).Should().Equal("Agents:support:Instructions", "Agents:billing:Model");
    }

    [Fact]
    public async Task Every_registered_version_is_recorded_with_its_hash_when_the_catalogue_is_first_used()
    {
        using var services = Services(b => b.AddAgent("support", a => a.WithVersion("1").WithInstructions("Help.").UseModel("scripted/helper")));
        await services.GetRequiredService<IAgentCatalog>().FindAsync("support", null, TenantId.Default, Ct);
        var recorded = await services.GetRequiredService<IAgentVersionStore>().GetAsync("support", "1", Ct);
        recorded!.ConfigHash.Should().Be(services.GetRequiredService<IAgentCatalog>().Registered.Single().ConfigHash);
        recorded.Definition.GetProperty("instructions").GetString().Should().Be("Help.");
    }

    private static ServiceProvider Services(Action<PrismAgentsBuilder> agents)
    {
        var services = new ServiceCollection();
        agents(services.AddPrismAgents(o => o.Tenancy.SingleTenant()));
        return services.BuildServiceProvider();
    }
}
