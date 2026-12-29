using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Access;
using PrismRag.Abstractions.Operations;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Platform.Application;
using PrismRag.Platform.Endpoints;

namespace PrismRag.Platform;

/// <summary>
/// Usage, quotas and data retention (WP-9.3): the quota service and its settings, the retention policy and its job on
/// the scheduler role, the purge of temporary blobs, the deletion completeness check, and tenant exports.
/// </summary>
internal static class DataLifecycleRegistration
{
    public static IServiceCollection AddDataLifecycle(this IServiceCollection services)
    {
        services.TryAddSingleton(provider => provider.GetService<IConfiguration>()?.GetSection(TenantLimitsOptions.Section).Get<TenantLimitsOptions>() ?? new TenantLimitsOptions());
        services.AddSingleton<TenantLimits>();
        services.TryAddSingleton<ITenantLimits>(provider => provider.GetRequiredService<TenantLimits>());
        services.AddSingleton<QuotaService>();
        services.TryAddSingleton<IQuotaService>(provider => provider.GetRequiredService<QuotaService>());
        foreach (var key in QuotaSettings.All.Concat(RetentionPolicy.All))
        {
            services.AddSetting(key);
        }

        services.TryAddSingleton(provider => provider.GetService<IConfiguration>()?.GetSection(RetentionOptions.Section).Get<RetentionOptions>() ?? new RetentionOptions());
        services.TryAddSingleton(provider => provider.GetService<IConfiguration>()?.GetSection(TenantExportOptions.Section).Get<TenantExportOptions>() ?? new TenantExportOptions());
        services.AddSingleton<RetentionJobs>();
        services.AddHostedService(provider => provider.GetRequiredService<RetentionJobs>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRetentionPurger, TemporaryBlobPurger>());
        services.AddScoped<QuotaAdministration>();
        services.AddScoped<WorkspaceRetention>();
        services.AddScoped<DeletionCompletenessChecker>();
        services.AddScoped<TenantExportService>();
        services.AddJobHandler<TenantExportJob, TenantExportJobHandler>();

        // The tenants (C3.5, C6.5): their directory, which the principal middleware and the job workers ask where a tenant
        // stands, their administration and their erasure, with the platform's own erasers: the secrets of its webhooks,
        // then its rows, last of every module's.
        services.AddSingleton<TenantDirectory>();
        services.TryAddSingleton<ITenantDirectory>(provider => provider.GetRequiredService<TenantDirectory>());
        services.AddScoped<ITenantDataEraser, WebhookSecretEraser>();
        services.AddTenantRowEraser("platform", "webhook_deliveries", "webhook_subscriptions", "operations", "quota_usage", "quotas", "tenant_settings", "idempotency_records");
        services.AddScoped<TenantAdministration>();
        services.AddScoped<OperatorScope>();
        services.AddSingleton<TenantCrossing>();
        services.AddJobHandler<TenantErasureJob, TenantErasureJobHandler>();
        services.AddEndpointModule<DataLifecycleEndpointModule>();
        return services;
    }
}
