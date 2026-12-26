using PrismRag.Abstractions.Operations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Platform.Administration;
using PrismRag.Platform.Application;
using PrismRag.Platform.Contracts;
using PrismRag.Platform.Endpoints;
using PrismRag.Platform.Infrastructure;
using PrismRag.Platform.Maintenance;

namespace PrismRag.Platform;

/// <summary>
/// The Platform module as a host sees it: runtime settings, the audit log, long-running operations and the system
/// information (WP-1.11), the upkeep of every module's partitioned tables on the scheduler role (WP-2.7), and the
/// administration of the platform: the settings catalogue, the hosts' heartbeats, the system status, the plugin
/// inventory and the dead letters (WP-9.2), and the workspaces' own trace export endpoints (WP-9.8). Both hosts register
/// it; the API host maps its routes with every module's.
/// </summary>
public static class PlatformModule
{
    /// <summary>
    /// Registers the module: its context, the settings with their cache and change listener, the audit log, the
    /// operation tracker and its routes. Without a database the settings answer their defaults and nothing is audited.
    /// </summary>
    public static IServiceCollection AddPlatformModule(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<PlatformDbContext>();
        services.AddSingleton<SettingsService>();
        services.AddSingleton<ISettings>(provider => provider.GetRequiredService<SettingsService>());
        services.AddSingleton<SettingsChangeListener>();
        services.AddHostedService(provider => provider.GetRequiredService<SettingsChangeListener>());
        if (services.Any(descriptor => descriptor.ServiceType == typeof(PersistenceOptions)))
        {
            services.AddSingleton<IAuditLog, AuditLogWriter>();
            services.TryAddSingleton<PrismRag.Abstractions.Hosting.IKnowledgeAuditSink, PlatformAuditSink>();

            // The audit log is kept whole; its partitions are made ahead and never dropped.
            services.AddPartitionedTable(AuditTables.Events, monthsAhead: 3, retentionMonths: null);
            services.AddSingleton<PartitionMaintenance>();
            services.AddHostedService<PartitionMaintenanceJob>();
        }

        // The administration of WP-9.2: the settings catalogue, the log level every host applies, the hosts' heartbeats,
        // the system status and the plugin inventory.
        services.AddSingleton<RuntimeSettingsCatalog>();
        services.AddSetting(PlatformSettings.LogLevel);
        services.AddSingleton<RuntimeLogLevel>();
        services.AddSingleton<IConfigureOptions<LoggerFilterOptions>>(provider => provider.GetRequiredService<RuntimeLogLevel>());
        services.AddSingleton<IOptionsChangeTokenSource<LoggerFilterOptions>>(provider => provider.GetRequiredService<RuntimeLogLevel>());
        services.AddSingleton<RuntimeLogLevelApplier>();
        services.AddHostedService(provider => provider.GetRequiredService<RuntimeLogLevelApplier>());
        services.TryAddSingleton<IDependencyHealth, DependencyHealth>();
        services.AddSingleton<SystemStatusService>();
        services.AddSingleton<PluginInventory>();
        if (services.Any(descriptor => descriptor.ServiceType == typeof(PersistenceOptions)))
        {
            services.Replace(ServiceDescriptor.Singleton<IHostHeartbeatWriter, PostgresHostHeartbeatWriter>());
        }

        services.AddScoped<AuditLogReader>();
        services.AddScoped<OperationTracker>();
        services.AddScoped<IOperationTracker>(provider => provider.GetRequiredService<OperationTracker>());
        services.AddPrismRagEndpointSecurity();
        services.AddEndpointModule<PlatformEndpointModule>();

        // Outbound webhooks (WP-8.9): subscriptions, the events of other modules they deliver, and the delivery job,
        // which posts through the guarded client the hosts register.
        services.AddScoped<WebhookService>();
        services.AddScoped<WebhookPublisher>();
        services.AddJobHandler<WebhookDeliveryJob, WebhookDeliveryJobHandler>();
        services.AddIntegrationEventHandler<IngestedDocument, DocumentIngestedWebhooks, PlatformDbContext>(DocumentIngestedWebhooks.Consumer);
        services.AddIntegrationEventHandler<FailedDocument, DocumentFailedWebhooks, PlatformDbContext>(DocumentFailedWebhooks.Consumer);
        services.AddIntegrationEventHandler<DeletedDataset, DatasetDeletedWebhooks, PlatformDbContext>(DatasetDeletedWebhooks.Consumer);
        services.AddIntegrationEventHandler<EndedSync, SyncWebhooks, PlatformDbContext>(SyncWebhooks.Consumer);
        services.AddIntegrationEventHandler<EndedRun, RunWebhooks, PlatformDbContext>(RunWebhooks.Consumer);
        services.AddIntegrationEventHandler<SuspendedRun, RunSuspendedWebhooks, PlatformDbContext>(RunSuspendedWebhooks.Consumer);
        services.AddIntegrationEventHandler<GivenFeedback, FeedbackWebhooks, PlatformDbContext>(FeedbackWebhooks.Consumer);
        services.AddEndpointModule<WebhookEndpointModule>();

        // The code sandbox's configuration (WP-6.10).
        services.AddSingleton<SandboxAdministration>();
        services.AddEndpointModule<SandboxEndpointModule>();

        // Usage, quotas and data retention (WP-9.3).
        services.AddDataLifecycle();

        // The workspaces' own trace export endpoints (WP-9.8): the routes, and their loading on every host.
        services.AddScoped<TraceExportService>();
        services.AddSingleton<TraceExportLoader>();
        services.AddHostedService(provider => provider.GetRequiredService<TraceExportLoader>());
        services.AddEndpointModule<TraceExportEndpointModule>();
        return services;
    }
}
