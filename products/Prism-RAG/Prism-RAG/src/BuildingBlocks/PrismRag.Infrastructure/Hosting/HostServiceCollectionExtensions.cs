using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PrismRag.Infrastructure.Dispatching;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Plugins;
using PrismRag.Infrastructure.Security;
using PrismRag.Infrastructure.Telemetry;
using PrismRag.Infrastructure.Tenancy;

namespace PrismRag.Infrastructure.Hosting;

/// <summary>What the API host and the worker set up the same way.</summary>
public static class HostServiceCollectionExtensions
{
    /// <summary>
    /// Registers the roles of the host, its plugins with their readiness check, the database when one is
    /// configured (with the check that refuses a schema the host cannot run against), the dispatcher, the outbox
    /// dispatcher and the event consumers, the job worker for the queues the host serves, graceful shutdown and the heartbeat. Returns the roles, so that the host can register the services of each role it runs.
    /// </summary>
    /// <param name="services">The service collection of the host.</param>
    /// <param name="configuration">The configuration of the host.</param>
    /// <param name="environment">The environment of the host.</param>
    /// <param name="kind">Which host this is.</param>
    /// <param name="catalog">The compiled-in plugins. When null they are read from the entry assembly.</param>
    public static HostRoleOptions AddPrismRagHost(
        this IServiceCollection services,
        IConfiguration configuration,
        IHostEnvironment environment,
        HostKind kind,
        PluginCatalog? catalog = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var roles = services.AddHostRoles(configuration, kind);
        services.TryAddSingleton(TimeProvider.System);

        services.AddPrismRagSecretRedaction();

        // The redaction hook of model calls and logs (NFR-PRIV-005), when the deployment turns it on.
        services.AddPrismRagRedaction(configuration);
        services.AddPrismRagTelemetry(configuration);
        services.AddPrismRagTenancy();
        services.AddPrismRagPersistence(configuration);
        services.AddPrismRagPlugins(configuration, environment, catalog);
        services.AddPrismRagDispatching();
        services.AddPrismRagMessaging();
        services.AddPrismRagJobs(configuration);
        services.AddHealthChecks().AddCheck<PluginReadinessCheck>(PluginReadinessCheck.Name);

        services.AddSingleton(provider =>
            new GracefulShutdown(provider.GetRequiredService<TimeProvider>(), provider.GetRequiredService<ILogger<GracefulShutdown>>()).Configure(configuration));
        services.AddHostedService(provider => provider.GetRequiredService<GracefulShutdown>());

        services.TryAddSingleton<IHostHeartbeatWriter, NullHostHeartbeatWriter>();
        services.AddHostedService<HostHeartbeatService>();
        return roles;
    }
}
