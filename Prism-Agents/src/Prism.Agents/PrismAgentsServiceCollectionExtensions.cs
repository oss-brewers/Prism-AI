using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Prism.Agents.Configuration;
using Prism.Agents.Definition;
using Prism.Agents.Hosting;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Storage.InMemory;
using Prism.Agents.Tenancy;

namespace Prism.Agents;

/// <summary>Adds Prism-Agents to a host's services (design 01, section 6; PLT-6).</summary>
public static class PrismAgentsServiceCollectionExtensions
{
    /// <summary>Adds the engine of Prism-Agents. Its settings are bound from <c>Prism:Agents</c> of the configuration given, then changed by
    /// <paramref name="configure"/>, and validated when the host starts. A default is registered only where the host registered nothing of
    /// its own, before or after this call. Calling it again adds the configuration and changes, and nothing else.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="configuration">The configuration to bind <c>Prism:Agents</c> from; none when null.</param>
    /// <param name="configure">Changes to the settings, applied after the configuration.</param>
    /// <returns>The builder that adapters attach to.</returns>
    public static PrismAgentsBuilder AddPrismAgents(this IServiceCollection services, IConfiguration? configuration = null, Action<PrismAgentsOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = services.AddOptions<PrismAgentsOptions>();
        if (configuration is not null)
        {
            options.Bind(configuration.GetSection(PrismAgentsOptions.SectionName));
        }

        if (configure is not null)
        {
            options.Configure(configure);
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<PrismAgentsOptions>, PrismAgentsOptionsValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, PrismAgentsStartupCheck>());

        // The stores: in memory unless the host registered its own (design 02, section 11; DX-1). The six share one state per provider.
        var stores = new InMemoryStoreHolder();
        services.TryAddSingleton<IRunStore>(sp => stores.Get(sp).Runs);
        services.TryAddSingleton<IStepJournal>(sp => stores.Get(sp).Journal);
        services.TryAddSingleton<ISessionStore>(sp => stores.Get(sp).Sessions);
        services.TryAddSingleton<ITenantStore>(sp => stores.Get(sp).Tenants);
        services.TryAddSingleton<IAuditStore>(sp => stores.Get(sp).Audit);
        services.TryAddSingleton<IFileStore>(sp => stores.Get(sp).Files);
        services.TryAddSingleton<IAgentVersionStore, InMemoryAgentVersionStore>();

        // The catalogue, the tenant resolver the settings imply, and the runner (design 04, sections 2.2 and 4; design 09, section 1).
        services.TryAddSingleton<IAgentCatalog, AgentCatalog>();
        services.TryAddSingleton<ITenantResolver, OptionsTenantResolver>();
        services.TryAddSingleton<IAgentRunner, AgentRunner>();

        // Tenant administration, over the settings in effect that the runner, the sandbox policy and the secret cache share (design 09, sections
        // 2, 5 and 7; design 10, section 2).
        services.TryAddSingleton<ITenantAdministration>(sp => new TenantAdministration(sp.GetRequiredService<ITenantStore>(), sp.GetRequiredService<IAuditStore>(),
            PolicyServices.Of(sp).Settings, sp.GetRequiredService<TimeProvider>()));

        // The stepper that run hosts advance runs with (design 08, section 1). It keeps no state between two calls.
        services.TryAddSingleton<IRunStepper, RunStepper>();
        return new PrismAgentsBuilder(services);
    }

    /// <summary>Adds the engine of Prism-Agents with settings given in code, such as <c>o =&gt; o.Tenancy.SingleTenant()</c>.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="configure">The settings.</param>
    /// <returns>The builder that adapters attach to.</returns>
    public static PrismAgentsBuilder AddPrismAgents(this IServiceCollection services, Action<PrismAgentsOptions> configure) =>
        services.AddPrismAgents(configuration: null, configure ?? throw new ArgumentNullException(nameof(configure)));
}
