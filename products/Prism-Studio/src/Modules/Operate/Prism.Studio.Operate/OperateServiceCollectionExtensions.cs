using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Operations;
using Prism.Studio.Operate.Audit;
using Prism.Studio.Operate.Evaluation;
using Prism.Studio.Operate.Health;
using Prism.Studio.Operate.Inbox;
using Prism.Studio.Operate.Usage;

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

        // T11.2: the inbox's streams, its notifications and their email.
        services.TryAddSingleton<InboxEvents>();
        services.TryAddSingleton<INotificationStore, PostgreSqlNotificationStore>();
        services.TryAddSingleton<IInboxRecipients, PostgreSqlInboxRecipients>();
        services.TryAddSingleton<Apps.IInboxSignals, InboxSignals>();
        services.TryAddSingleton<NotificationService>();
        services.AddEndpointModule<NotificationEndpoints>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, InboxMailWorker>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Workspaces.IPrivacyParticipant, InboxPrivacy>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Workspaces.IRetentionParticipant, Evaluation.EvaluationRetention>());
        services.TryAddSingleton<AuditExportStore>();
        services.TryAddSingleton<AuditTrailService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IOperationSource, AuditExportOperations>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, AuditExportWorker>());
        services.TryAddSingleton<SystemHealthService>();

        // T11.3: usage and cost, from Prism Gateway's ledger through the model plane.
        services.TryAddScoped<UsageService>();
        services.AddEndpointModule<UsageEndpoints>();
        services.AddEndpointModule<OperateEndpoints>();

        // T11.5: evaluation sets, their runs as the job evaluation-run where apps run, and the gate of a live version, which replaces T9.3's.
        services.TryAddSingleton<EvaluationStore>();
        services.Replace(ServiceDescriptor.Singleton<Apps.IEvaluationResults, EvaluationResults>());
        services.TryAddSingleton(sp => new ModelGrader(sp.GetService<Planes.IModelPlane>()));
        services.TryAddSingleton(sp => new CaseEvaluator(sp.GetService<Apps.IEvaluationCaseRunner>(), sp.GetRequiredService<ModelGrader>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddScoped(sp => new EvaluationService(sp.GetRequiredService<EvaluationStore>(), sp.GetRequiredService<Workspaces.IWorkspaceContext>(),
            sp.GetRequiredService<Design.IDesignDrafts>(), sp.GetRequiredService<Design.IDesignVersions>(), sp.GetRequiredService<Infrastructure.Jobs.IJobQueue>(),
            sp.GetRequiredService<Infrastructure.Audit.IStudioAuditor>(), sp.GetRequiredService<TimeProvider>(), sp.GetService<Publishing.IDraftTests>(),
            sp.GetService<Apps.IRunCaseSources>(), sp.GetService<Apps.IEvaluationGateUsers>()));
        services.AddEndpointModule<EvaluationEndpoints>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Microsoft.Extensions.Hosting.IHostedService, EvaluationWorker>());
        return services;
    }
}
