using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Messaging;
using Prism.Studio.Infrastructure.Tenancy;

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
        services.TryAddSingleton<Prism.Studio.Effects.IRunEffectLedger, PostgreSqlRunEffectLedger>();
        services.TryAddSingleton<ILeaseStore, PostgreSqlLeaseStore>();
        services.TryAddSingleton<IInbox, PostgreSqlInbox>();
        services.TryAddSingleton<OutboxWriter>();
        services.TryAddSingleton<ISystemScopeAuditor, LoggingSystemScopeAuditor>();
        services.TryAddSingleton<SystemScope>();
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
