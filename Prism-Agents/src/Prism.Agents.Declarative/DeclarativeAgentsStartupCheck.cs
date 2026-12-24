using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Declarative;

/// <summary>Checks every declared agent when the host starts, after the engine's own check (design 01, section 7; EXT-3): each is found through
/// the catalogue, which validates it against the deployment's ceiling and Prism Gateway's catalogue and records its version, as it does a
/// definition from any source. Every error of every declared agent is reported at once, keyed by its configuration setting.</summary>
internal sealed class DeclarativeAgentsStartupCheck(IServiceProvider services) : IHostedLifecycleService
{
    public async Task StartingAsync(CancellationToken cancellationToken)
    {
        var source = services.GetRequiredService<ConfigurationAgentDefinitionSource>();
        var catalog = services.GetRequiredService<IAgentCatalog>();
        var options = services.GetService<IOptions<PrismAgentsOptions>>()?.Value ?? new PrismAgentsOptions();
        var tenant = options.Tenancy.Mode == TenancyMode.SingleTenant && TenantId.TryParse(options.Tenancy.DefaultTenant, out var single) ? single : TenantId.System;
        var errors = new List<ConfigurationError>();
        foreach (var name in source.Names)
        {
            try
            {
                await catalog.FindAsync(name, null, tenant, cancellationToken);
            }
            catch (AgentConfigurationException exception)
            {
                var tools = source.ToolsOf(name);
                errors.AddRange(exception.Errors.Select(e => ConfigurationAgentDefinitionSource.KeyOf(name, e, tools)));
            }
        }

        if (errors.Count > 0)
        {
            throw new AgentConfigurationException(errors);
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
