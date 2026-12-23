using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Prism.Agents.Models;
using Prism.Agents.Testing;
using Prism.Agents.Tools;
using Prism.Gateway;
using static Prism.Agents.Tests.Models.ModelChains;

namespace Prism.Agents.Tests.Models;

/// <summary>WP-1.4: a step asks Prism Gateway for its client with one request that says who, for what and within which deadline (design 05,
/// section 2; GWY-7), and a host with agents and no gateway does not start (design 05, section 7).</summary>
[Trait("Category", "Component")]
public sealed class ModelAccessTests
{
    [Fact]
    public async Task The_request_carries_tenant_target_fallbacks_requirements_deadline_and_every_tag()
    {
        var recording = new RecordingGateway();
        await using var host = await AgentTestHost.Create()
            .WithModels(p =>
            {
                p.AddChatModel("helper").Enqueue(ScriptedSteps.Answer("Order 42 left on Monday."));
                p.AddChatModel("backup");
            })
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/helper").WithFallback("scripted/backup")
                .AddTool(Definition.Agents.FindOrder, ToolRisk.ReadOnly))
            .RecordingRequests(recording)
            .BuildAsync(Ct);
        var context = Context(host);
        context.BeginStep(2, TimeSpan.FromMinutes(4));
        var expectedDeadline = host.Time.GetUtcNow() + TimeSpan.FromMinutes(4);

        var response = await Chain(host, context).Client.GetResponseAsync([Ask()], WithTool(), Ct);

        response.Text.Should().Be("Order 42 left on Monday.");
        var request = recording.Requests.Should().ContainSingle().Which;
        request.Tenant.Should().Be("default");
        request.Target.Should().Be(ModelTarget.FromModelRef(ModelRef.Parse("scripted/helper")));
        request.Fallbacks.Should().Equal(ModelRef.Parse("scripted/backup"));
        request.Requires.Should().Be(ModelCapabilities.Tools);
        request.Deadline.Should().Be(expectedDeadline);
        request.Use.Feature.Should().Be("agents.run");
        request.Use.Lane.Should().Be(ModelLane.Interactive);
        request.Use.Tags.Should().BeEquivalentTo(new ModelCallTags
        {
            RunId = context.Run.ToString(),
            SessionId = context.Session.ToString(),
            UserId = User.ToString(),
            Agent = "support",
            Step = 2,
        });
        request.Use.Tags.Validate().Should().BeNull("tags are identifiers within the gateway's limits");
    }

    [Fact]
    public async Task Each_step_asks_once_with_its_own_request_and_no_request_is_shared_across_tenants()
    {
        var recording = new RecordingGateway();
        await using var host = await AgentTestHost.Create()
            .WithModels(p => p.AddChatModel("helper").Enqueue(ScriptedSteps.Answer("one"), ScriptedSteps.Answer("two"), ScriptedSteps.Answer("three")))
            .WithAgent("support", a => a.WithInstructions("You resolve order problems.").UseModel("scripted/helper"))
            .RecordingRequests(recording)
            .BuildAsync(Ct);
        var first = Context(host);
        var second = Context(host, tenant: "acme");
        var chainA = Chain(host, first);
        var chainB = Chain(host, second);

        first.BeginStep(0, TimeSpan.FromMinutes(10));
        await chainA.Client.GetResponseAsync([Ask()], cancellationToken: Ct);
        second.BeginStep(0, TimeSpan.FromMinutes(10));
        await chainB.Client.GetResponseAsync([Ask()], cancellationToken: Ct);
        first.BeginStep(1, TimeSpan.FromMinutes(9));
        await chainA.Client.GetResponseAsync([Ask("And order 43?")], cancellationToken: Ct);

        var requests = recording.Requests.ToList();
        requests.Select(r => (r.Tenant, r.Use.Tags.RunId, r.Use.Tags.Step)).Should().Equal(
            ("default", first.Run.ToString(), 0), ("acme", second.Run.ToString(), 0), ("default", first.Run.ToString(), 1));
        requests.Should().OnlyHaveUniqueItems(r => (object)r, "each step asks with a request of its own");
        (first.RequestsInStep, second.RequestsInStep).Should().Be((1, 1));
        host.Model("helper").Calls.Should().Be(3);
    }

    [Fact]
    public async Task A_host_with_an_agent_and_no_gateway_fails_to_start_with_the_fix()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = Environments.Development });
        builder.Services.AddPrismAgents(o => o.Tenancy.SingleTenant()).AddAgent("support", a => a.WithInstructions("Help.").UseModel("scripted/helper"));
        using var host = builder.Build();

        var start = () => host.StartAsync(Ct);

        var error = (await start.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().ContainSingle().Which;
        (error.Code, error.Setting).Should().Be((AgentErrorCodes.ConfigurationInvalid, "Prism:Gateway"));
        error.Fix.Should().Contain("AddPrismGateway");
    }

    [Fact]
    public async Task A_host_with_no_agent_starts_without_a_gateway_and_a_chain_without_one_is_refused_with_the_fix()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = Environments.Development });
        builder.Services.AddPrismAgents(o => o.Tenancy.SingleTenant());
        using var host = builder.Build();
        await host.StartAsync(Ct);

        var context = new RunModelContext(Tenancy.TenantId.Default, RunId.New(TimeProvider.System), SessionId.New(TimeProvider.System), null,
            Definition.Agents.Support().Build(), new ModelBudget(1000, null), TimeProvider.System);
        var create = () => new ModelChainFactory(host.Services).Create(context, new MemoryJournal());

        create.Should().Throw<AgentException>().Which.Error.Should().Match<AgentError>(e => e.Code == AgentErrorCodes.ConfigurationInvalid && e.Message.Contains("AddPrismGateway"));
        await host.StopAsync(Ct);
    }

    [Fact]
    public async Task A_definition_source_needs_the_gateway_too()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = Environments.Development });
        builder.Services.AddPrismAgents(o => o.Tenancy.SingleTenant());
        builder.Services.AddSingleton<IAgentDefinitionSource>(new Definition.DictionarySource());
        using var host = builder.Build();

        var start = () => host.StartAsync(Ct);

        (await start.Should().ThrowAsync<AgentConfigurationException>()).Which.Errors.Should().ContainSingle().Which.Setting.Should().Be("Prism:Gateway");
    }

    [Fact]
    public void A_step_is_begun_before_its_request_is_made()
    {
        var context = new RunModelContext(Tenancy.TenantId.Default, RunId.New(TimeProvider.System), SessionId.New(TimeProvider.System), null,
            Definition.Agents.Support().Build(), new ModelBudget(1000, null), TimeProvider.System);

        var request = () => StepModelClientFactory.CreateRequest(context, [Ask()], null);

        request.Should().Throw<InvalidOperationException>().WithMessage("*BeginStep*");
        context.BeginStep(0, TimeSpan.FromSeconds(-5));
        StepModelClientFactory.CreateRequest(context, [Ask()], null).Use.Tags.UserId.Should().BeNull("a run that acts for no user has no user tag");
        context.ActiveTimeEnded().Should().BeTrue("a spent active time leaves a deadline of now");
    }
}
