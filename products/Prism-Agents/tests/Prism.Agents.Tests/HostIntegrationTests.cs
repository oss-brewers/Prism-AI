using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Time.Testing;

namespace Prism.Agents.Tests;

/// <summary>WP-0.3: the core in a .NET generic host (design 01, section 6; PLT-6, EXT-1).</summary>
[Trait("Category", "Component")]
public sealed class HostIntegrationTests
{
    [Fact]
    public async Task A_console_host_with_AddPrismAgents_and_nothing_else_starts_and_stops_cleanly()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = Environments.Development });
        builder.Services.AddPrismAgents();
        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task AddPrismAgents_in_a_generic_host_resolves_every_service_it_registers()
    {
        var services = new ServiceCollection();
        var before = services.Count;
        services.AddPrismAgents(new ConfigurationBuilder().Build());
        var added = services.Skip(before).Select(d => d.ServiceType).Distinct().ToList();
        added.Should().Contain([typeof(TimeProvider), typeof(IValidateOptions<PrismAgentsOptions>), typeof(IHostedService)]);
        await using var provider = services.BuildServiceProvider(new ServiceProviderOptions { ValidateOnBuild = true, ValidateScopes = true });
        foreach (var type in added.Where(t => !t.IsGenericTypeDefinition))
        {
            provider.GetServices(type).Should().NotBeEmpty(type.Name);
        }

        provider.GetRequiredService<IOptions<PrismAgentsOptions>>().Value.Should().NotBeNull();
        provider.GetRequiredService<TimeProvider>().Should().BeSameAs(TimeProvider.System);
    }

    [Fact]
    public void A_service_the_host_registered_first_is_kept()
    {
        var clock = new FakeTimeProvider();
        var services = new ServiceCollection().AddSingleton<TimeProvider>(clock);
        services.AddPrismAgents();
        services.BuildServiceProvider().GetRequiredService<TimeProvider>().Should().BeSameAs(clock);
    }

    [Fact]
    public void A_service_the_host_registers_after_wins_too()
    {
        var clock = new FakeTimeProvider();
        var services = new ServiceCollection();
        services.AddPrismAgents().UseTimeProvider(clock);
        services.BuildServiceProvider().GetRequiredService<TimeProvider>().Should().BeSameAs(clock);
    }

    [Fact]
    public async Task The_core_starts_with_no_configuration_section_at_all()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = Environments.Development });
        builder.Services.AddPrismAgents(builder.Configuration);
        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        var options = host.Services.GetRequiredService<IOptions<PrismAgentsOptions>>().Value;
        options.Limits.MaxSteps.Should().Be(25);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task Settings_are_bound_from_Prism_Agents_then_changed_in_code()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Agents:Limits:MaxSteps"] = "40",
            ["Prism:Agents:Limits:Ceiling:MaxSteps"] = "60",
            ["Prism:Agents:Tenancy:Mode"] = "SingleTenant",
            ["Prism:Agents:Tenancy:DeletionGrace"] = "2.00:00:00",
        });
        builder.Services.AddPrismAgents(builder.Configuration, o => o.Limits.MaxTokens = 1000);
        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        var options = host.Services.GetRequiredService<IOptions<PrismAgentsOptions>>().Value;
        (options.Limits.MaxSteps, options.Limits.Ceiling.MaxSteps, options.Limits.MaxTokens).Should().Be((40, 60, 1000L));
        (options.Tenancy.Mode, options.Tenancy.DeletionGrace).Should().Be((TenancyMode.SingleTenant, TimeSpan.FromDays(2)));
        await host.StopAsync(TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task An_invalid_configuration_fails_start_up_with_every_error_listed()
    {
        var started = false;
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = Environments.Development });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Prism:Agents:Limits:MaxSteps"] = "0",
            ["Prism:Agents:Limits:MaxDepth"] = "50",
            ["Prism:Agents:Tenancy:DefaultTenant"] = "not valid",
        });
        builder.Services.AddHostedService(_ => new Probe(() => started = true));
        builder.Services.AddPrismAgents(builder.Configuration, o => o.Tenancy.SingleTenant(o.Tenancy.DefaultTenant));
        using var host = builder.Build();
        var start = () => host.StartAsync(TestContext.Current.CancellationToken);
        var thrown = await start.Should().ThrowAsync<AgentConfigurationException>();
        thrown.Which.Errors.Select(e => e.Setting).Should().BeEquivalentTo(
            "Prism:Agents:Limits:MaxSteps", "Prism:Agents:Limits:MaxDepth", "Prism:Agents:Tenancy:DefaultTenant");
        thrown.Which.Message.Should().Contain("3 errors");
        started.Should().BeFalse("the options are checked before any hosted service starts");
    }

    [Fact]
    public async Task Reading_invalid_options_at_run_time_fails_too()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents(o => o.Limits.MaxSteps = -1);
        await using var provider = services.BuildServiceProvider();
        var read = () => provider.GetRequiredService<IOptions<PrismAgentsOptions>>().Value;
        read.Should().Throw<OptionsValidationException>().WithMessage("*Prism:Agents:Limits:MaxSteps*");
    }

    [Fact]
    public void Calling_AddPrismAgents_twice_registers_the_core_once()
    {
        var services = new ServiceCollection();
        services.AddPrismAgents();
        services.AddPrismAgents(o => o.Limits.MaxSteps = 30);
        services.Count(d => d.ServiceType == typeof(TimeProvider)).Should().Be(1);
        services.Where(d => d.ServiceType == typeof(IHostedService)).Select(d => d.ImplementationType).Should().OnlyHaveUniqueItems()
            .And.HaveCount(3, "the start-up check, the in-process run host's lifetime (WP-1.8) and the retention service (WP-3.10), each once");
        services.Count(d => d.ServiceType == typeof(IValidateOptions<PrismAgentsOptions>)).Should().Be(1);
        services.BuildServiceProvider().GetRequiredService<IOptions<PrismAgentsOptions>>().Value.Limits.MaxSteps.Should().Be(30);
    }

    [Fact]
    public async Task Disposal_of_the_host_disposes_the_runtime()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true, EnvironmentName = Environments.Development });
        builder.Services.AddPrismAgents();
        var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        var services = host.Services;
        await host.StopAsync(TestContext.Current.CancellationToken);
        host.Dispose();
        var resolve = () => services.GetRequiredService<IOptions<PrismAgentsOptions>>();
        resolve.Should().Throw<ObjectDisposedException>();
    }

    [Fact]
    public void AddPrismAgents_refuses_nulls()
    {
        var noServices = () => ((IServiceCollection)null!).AddPrismAgents();
        noServices.Should().Throw<ArgumentNullException>();
        var noConfigure = () => new ServiceCollection().AddPrismAgents((Action<PrismAgentsOptions>)null!);
        noConfigure.Should().Throw<ArgumentNullException>();
    }

    private sealed class Probe(Action onStart) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            onStart();
            return Task.CompletedTask;
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
