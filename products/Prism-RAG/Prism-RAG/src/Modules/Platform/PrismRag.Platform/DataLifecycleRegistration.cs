using PrismRag.Abstractions.Operations;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Infrastructure.Api;
using PrismRag.Infrastructure.Jobs;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.Abstractions.Access;
using PrismRag.Platform.Application;
using PrismRag.Platform.Endpoints;

namespace PrismRag.Platform;

/// <summary>
/// Usage, quotas and data retention (WP-9.3): the quota service and its settings, the retention policy and its job on
/// the scheduler role, the purge of temporary blobs, the deletion completeness check, and workspace exports.
/// </summary>
internal static class DataLifecycleRegistration
{
    public static IServiceCollection AddDataLifecycle(this IServiceCollection services)
    {
        services.AddSingleton<QuotaService>();
        services.TryAddSingleton<IQuotaService>(provider => provider.GetRequiredService<QuotaService>());
        foreach (var key in QuotaSettings.All.Concat(RetentionPolicy.All))
        {
            services.AddSetting(key);
        }

        services.TryAddSingleton(provider => provider.GetService<IConfiguration>()?.GetSection(RetentionOptions.Section).Get<RetentionOptions>() ?? new RetentionOptions());
        services.TryAddSingleton(provider => provider.GetService<IConfiguration>()?.GetSection(WorkspaceExportOptions.Section).Get<WorkspaceExportOptions>() ?? new WorkspaceExportOptions());
        services.AddSingleton<RetentionJobs>();
        services.AddHostedService(provider => provider.GetRequiredService<RetentionJobs>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRetentionPurger, TemporaryBlobPurger>());
        services.AddScoped<QuotaAdministration>();
        services.AddScoped<WorkspaceRetention>();
        services.AddScoped<DeletionCompletenessChecker>();
        services.AddScoped<WorkspaceExportService>();
        services.AddJobHandler<WorkspaceExportJob, WorkspaceExportJobHandler>();

        // The tenants (C3.5): their directory, which the principal middleware asks whether a tenant is suspended, their
        // administration and their erasure.
        services.TryAddSingleton<WorkspaceRowEraser>();
        services.AddSingleton<TenantDirectory>();
        services.TryAddSingleton<IWorkspaceDirectory>(provider => provider.GetRequiredService<TenantDirectory>());
        services.AddScoped<TenantAdministration>();
        services.AddScoped<OperatorScope>();
        services.AddJobHandler<TenantErasureJob, TenantErasureJobHandler>();
        services.AddEndpointModule<DataLifecycleEndpointModule>();
        return services;
    }
}
