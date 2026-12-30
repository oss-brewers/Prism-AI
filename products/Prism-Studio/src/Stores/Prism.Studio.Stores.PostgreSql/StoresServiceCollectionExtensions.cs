using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.DataProtection.KeyManagement;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Messaging;
using Prism.Studio.Infrastructure.Security;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Stores.PostgreSql.Security;

namespace Prism.Studio.Stores.PostgreSql;

/// <summary>Registers Studio's store on the host's <see cref="NpgsqlDataSource"/>.</summary>
public static class StoresServiceCollectionExtensions
{
    /// <summary>Adds the data source wrapper, the job queue, the leases, the outbox writer and dispatcher, the inbox and the system scope.</summary>
    public static IServiceCollection AddPrismStudioStores(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new StudioDataSource(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IJobQueue, PostgreSqlJobQueue>();
        services.TryAddSingleton<PostgreSqlSecretNames>();
        services.TryAddSingleton<PostgreSqlContextBindings>();
        services.TryAddSingleton<Prism.Studio.Planes.IContextBindingSource>(sp => sp.GetRequiredService<PostgreSqlContextBindings>());
        services.TryAddSingleton<Prism.Studio.Effects.IRunEffectLedger, PostgreSqlRunEffectLedger>();
        services.TryAddSingleton<Prism.Studio.Effects.IRuntimeTimerStore, PostgreSqlRuntimeTimerStore>();
        services.TryAddSingleton<ILeaseStore, PostgreSqlLeaseStore>();
        services.TryAddSingleton<IInbox, PostgreSqlInbox>();
        services.TryAddSingleton<OutboxWriter>();
        services.TryAddSingleton<ISystemScopeAuditor, LoggingSystemScopeAuditor>();
        services.TryAddSingleton<SystemScope>();

        // The host's Data Protection, its key ring in PostgreSQL so that every instance reads what another protected (T4.7), unless the host
        // keeps it elsewhere; and the stores it protects: secrets' values, the signing keys of service tokens, the content keys.
        services.AddDataProtection().SetApplicationName("prism-studio");
        services.AddOptions<KeyManagementOptions>().Configure<StudioDataSource>((o, source) => o.XmlRepository ??= new PostgreSqlXmlRepository(source));
        services.TryAddSingleton<ProtectedSecretStore>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISecretWriter, ProtectedSecretStore>(sp => sp.GetRequiredService<ProtectedSecretStore>()));
        services.TryAddSingleton<SigningKeyRing>();
        services.TryAddSingleton<ContentKeyStore>();
        services.TryAddSingleton<EmbedTokenDirectory>();

        // Limits that hold across instances, and the audit records of a part that runs apart from the runtime (T4.8).
        services.TryAddSingleton<PostgreSqlRateLimiter>();
        services.TryAddSingleton<Infrastructure.Limits.IRateLimiter>(sp => sp.GetRequiredService<PostgreSqlRateLimiter>());
        services.TryAddSingleton<OutboxAuditor>();
        services.TryAddSingleton<AuditDelivery>();
        services.TryAddSingleton<ArtefactSweep>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Infrastructure.Health.ISystemHealthContributor, AuditOutboxHealth>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Infrastructure.Health.IDeploymentHealthContributor, AuditOutboxHealth>());
        return services;
    }

    /// <summary>Adds the outbox's delivery, for a role that delivers (design and apps, L11, section 3).</summary>
    public static IServiceCollection AddPrismStudioOutboxDispatch(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddHostedService<OutboxDispatcher>();
        return services;
    }
}
