using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Operations;
using Prism.Studio.Operate.Audit;
using Prism.Studio.Operate.Health;
using Prism.Studio.Operate.Inbox;

namespace Prism.Studio.Operate;

/// <summary>Registers the Operate module.</summary>
public static class OperateServiceCollectionExtensions
{
    /// <summary>Adds the inbox, the audit trail with its exports, operations, the health page, and their routes. The exports run where the agent
    /// plane is; elsewhere their worker leaves them for a host that has it.</summary>
    public static IServiceCollection AddPrismStudioOperate(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<InboxService>();
        services.AddEndpointModule<InboxEndpoints>();
        services.TryAddSingleton<AuditExportStore>();
        services.TryAddSingleton<AuditTrailService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IOperationSource, AuditExportOperations>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, AuditExportWorker>());
        services.TryAddSingleton<SystemHealthService>();
        services.AddEndpointModule<OperateEndpoints>();
        return services;
    }
}
