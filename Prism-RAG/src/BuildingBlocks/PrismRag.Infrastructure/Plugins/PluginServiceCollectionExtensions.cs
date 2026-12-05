using System.Reflection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using PrismRag.Abstractions.Messaging;
using PrismRag.Abstractions.Search;
using PrismRag.Abstractions.Security;
using PrismRag.Abstractions.Storage;

namespace PrismRag.Infrastructure.Plugins;

/// <summary>The entry point a host uses to load its plugins.</summary>
public static class PluginServiceCollectionExtensions
{
    /// <summary>
    /// Loads the plugins the configuration enables and registers what a host needs to use them: the plugin
    /// registry, the port selection, a resolver for every infrastructure port, the selected provider of
    /// every required port as a plain service, and the validator that runs before the host reports ready.
    /// </summary>
    /// <param name="services">The service collection of the host.</param>
    /// <param name="configuration">The configuration of the host.</param>
    /// <param name="environment">The environment of the host.</param>
    /// <param name="catalog">The compiled-in plugins. When null they are read from the entry assembly.</param>
    /// <exception cref="PluginLoadException">A plugin cannot be loaded as configured.</exception>
    public static IServiceCollection AddPrismRagPlugins(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        PluginCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);

        catalog ??= Assembly.GetEntryAssembly() is { } entry ? PluginCatalog.FromHost(entry) : PluginCatalog.Empty;

        var registry = PluginHost.Load(services, configuration, environment, catalog, PluginLoadOptions.FromConfiguration(configuration));

        var selection = PortSelectionOptions.FromConfiguration(configuration);
        services.AddSingleton(registry);
        services.AddSingleton(selection);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<Text.AnalyzerRegistry>();
        services.AddSingleton(typeof(PortResolver<>));

        // Application code asks for the port; which plugin answers is decided by configuration alone.
        AddSelected<ISearchIndexProvider>(services);
        AddSelected<IBlobStore>(services);
        AddSelected<IJobQueue>(services);
        AddSelected<IEventBus>(services);
        AddSelected<ILeaseProvider>(services);

        // The cache is optional: without a provider, each host keeps its caches in its own memory and asks for none.
        if (selection.ProviderFor(Abstractions.Plugins.PortId.Cache) is not null)
        {
            AddSelected<Microsoft.Extensions.Caching.Distributed.IDistributedCache>(services);
        }

        // A port whose interface lives in another contract assembly, such as the workflow host, is selected the same way.
        foreach (var serviceType in registry.Registrations
                     .Where(registration => registration.ServiceType is { } type && !InfrastructurePorts.TryGetPort(type, out _))
                     .Select(registration => registration.ServiceType!)
                     .Distinct())
        {
            var resolver = typeof(PortResolver<>).MakeGenericType(serviceType);
            services.TryAdd(ServiceDescriptor.Singleton(serviceType, provider => ((IPortResolver)provider.GetRequiredService(resolver)).ResolveProvider()));
        }

        // Every value the secret store reveals is masked in the logs from then on.
        services.AddSingleton<ISecretStore>(provider =>
        {
            var store = provider.GetRequiredService<PortResolver<ISecretStore>>().Resolve();
            return provider.GetService<Security.SecretRedactor>() is { } redactor ? new Security.RedactingSecretStore(store, redactor) : store;
        });

        // The sandbox is chosen at run time by a platform administrator, with the deployment's selection as the default.
        Sandbox.SandboxServiceCollectionExtensions.AddSandboxAccess(services);

        services.AddSingleton<PluginStartupValidator>();
        services.AddHostedService(provider => provider.GetRequiredService<PluginStartupValidator>());
        return services;
    }

    private static void AddSelected<TPort>(IServiceCollection services)
        where TPort : class =>
        services.AddSingleton(provider => provider.GetRequiredService<PortResolver<TPort>>().Resolve());
}
