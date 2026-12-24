using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Storage.InMemory;
using Prism.Gateway;
using Prism.Gateway.Testing;

namespace Prism.Agents.Conformance.Tests;

/// <summary>WP-1.3: the runtime starts with no database and no external service (DX-1), and the in-memory stores are refused in production
/// unless <c>Prism:Agents:Stores:InMemory:AllowInProduction</c> allows them (design 02, section 11).</summary>
[Trait("Category", "Component")]
public sealed class EmbeddedRuntimeTests
{
    [Fact]
    public async Task The_runtime_starts_and_runs_an_agent_with_no_database_and_no_external_service()
    {
        using var host = Build(Environments.Development);
        await host.StartAsync(TestContext.Current.CancellationToken);
        var services = host.Services;
        services.GetRequiredService<IRunStore>().Descriptor.Should().Be(InMemoryStores.Descriptor);
        var handle = await services.GetRequiredService<IAgentRunner>().StartAsync(
            new RunRequest { Agent = "support", Input = [new ChatMessage(ChatRole.User, "Where is my order?")] }, TestContext.Current.CancellationToken);
        var result = await handle.WaitAsync(TestContext.Current.CancellationToken);
        var run = await services.GetRequiredService<IRunStore>().GetAsync(handle.Tenant, handle.Id, TestContext.Current.CancellationToken);
        (run!.Status, run.AgentName, handle.Tenant.Value).Should().Be((RunStatus.Completed, "support", "default"), "the runner starts the run on the in-process host (WP-1.8)");
        result.Output.Should().Be("It left on Monday.");
        (await services.GetRequiredService<ITenantStore>().GetAsync(handle.Tenant, TestContext.Current.CancellationToken)).Should().NotBeNull("a single-tenant host creates its tenant");
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task In_memory_stores_are_refused_in_production_when_the_setting_does_not_allow_them()
    {
        using var host = Build(Environments.Production);
        var start = () => host.StartAsync(TestContext.Current.CancellationToken);
        var refused = (await start.Should().ThrowAsync<AgentConfigurationException>()).Which;
        refused.Errors.Should().ContainSingle().Which.Setting.Should().Be("Prism:Agents:Stores:InMemory:AllowInProduction");
        refused.Message.Should().Contain("IRunStore (in-memory)");
    }

    [Fact]
    public async Task In_memory_stores_start_in_production_when_the_setting_allows_them()
    {
        using var host = Build(Environments.Production, allow: true);
        await host.StartAsync(TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    private static IHost Build(string environment, bool allow = false)
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = environment });

        // Prism Gateway in the same process, with a scripted model: every model call of an agent goes to it (WP-1.4), and it needs no service.
        var models = new ScriptedModelProvider();
        models.AddChatModel("helper").Enqueue(ScriptedResponse.WithText("It left on Monday."));
        builder.Services.AddPrismGateway(builder.Configuration).AddModelProvider(models).AddDefaultConnection(new DefaultConnectionRegistration("scripted", models.Id, null));
        builder.Services.AddPrismAgents(o =>
        {
            o.Tenancy.SingleTenant();
            o.Stores.InMemory.AllowInProduction = allow;
        }).AddAgent("support", agent => agent.WithInstructions("You resolve order problems.").UseModel("scripted/helper"));
        return builder.Build();
    }
}
