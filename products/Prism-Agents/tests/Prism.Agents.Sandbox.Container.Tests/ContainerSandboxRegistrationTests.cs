using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Prism.Agents.Sandbox.Container.Tests;

/// <summary>WP-6.2: <c>AddContainerSandbox</c> (design 01, section 11): the provider is an <see cref="ISandboxProvider"/> the core's policy
/// chooses among, with its settings from <c>Prism:Agents:Sandbox:Container</c> validated when the host starts and every failure listed, and the
/// sweep of expired containers; calling it again adds nothing.</summary>
[Trait("Category", "Component")]
public sealed class ContainerSandboxRegistrationTests
{
    [Fact]
    public async Task The_provider_is_registered_once_as_a_sandbox_provider_with_its_settings_and_its_sweep()
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Prism:Agents:Sandbox:Container:WarmPool"] = "0" }).Build();
        var services = new ServiceCollection();
        services.AddPrismAgents().AddContainerSandbox(configuration).AddContainerSandbox(configure: o => o.MaxAge = TimeSpan.FromMinutes(20));
        services.Count(d => d.ServiceType == typeof(ISandboxProvider)).Should().Be(1);
        services.Count(d => d.ServiceType == typeof(IHostedService) && d.ImplementationType == typeof(ContainerSandboxSweeper)).Should().Be(1);
        await using var provider = services.BuildServiceProvider();
        var sandbox = provider.GetRequiredService<ISandboxProvider>().Should().BeOfType<ContainerSandboxProvider>().Which;
        (sandbox.Options.WarmPool, sandbox.Options.MaxAge).Should().Be((0, TimeSpan.FromMinutes(20)));
        sandbox.Should().BeSameAs(provider.GetRequiredService<ContainerSandboxProvider>());
    }

    [Fact]
    public async Task A_host_with_invalid_settings_does_not_start_and_every_failure_is_listed()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Services.AddPrismAgents(o => o.Tenancy.SingleTenant()).AddContainerSandbox(configure: o => { o.PythonImage = "python:latest"; o.WarmPool = -1; });
        using var host = builder.Build();
        var start = async () => await host.StartAsync(TestContext.Current.CancellationToken);
        var failure = (await start.Should().ThrowAsync<OptionsValidationException>()).Which;
        failure.Failures.Should().Contain(f => f.Contains("PythonImage", StringComparison.Ordinal) && f.Contains("not pinned by digest", StringComparison.Ordinal)).And.Contain(f => f.Contains("WarmPool", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_sweep_runs_in_the_background_and_a_failure_does_not_stop_the_host()
    {
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = Environments.Development });
        builder.Services.AddPrismAgents(o => o.Tenancy.SingleTenant())
            .AddContainerSandbox(configure: o => { o.Endpoint = new Uri("tcp://127.0.0.1:1"); o.WarmPool = 0; o.EngineTimeout = TimeSpan.FromSeconds(3); });
        using var host = builder.Build();
        await host.StartAsync(TestContext.Current.CancellationToken);
        await Task.Delay(500, TestContext.Current.CancellationToken);
        await host.StopAsync(TestContext.Current.CancellationToken);
    }
}
