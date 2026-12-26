using System.Text.Json;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using PrismRag.Abstractions.Agents;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Messaging;
using PrismRag.Infrastructure.Persistence;

namespace PrismRag.AI.Runs;

/// <summary>Registration of the workflow run service and what it needs.</summary>
public static class RunsServiceCollectionExtensions
{
    /// <summary>
    /// Registers the run service as <see cref="IWorkflowRunService"/>, <see cref="IWorkflowSource"/> and
    /// <see cref="IHostRunObserver"/>, the AI runtime's context, the PostgreSQL checkpoint store as the one every workflow
    /// host uses, the node catalogue of the registered node factories, the mapping of <see cref="RunCompleted"/>, the
    /// checkpoint retention, the run limits and options, the admission of runs, the child run coordinator, the effect
    /// ledger and the suspension expiry. The workflow host is a plugin, selected by
    /// <c>Prism:Rag:Plugins:WorkflowHost:Provider</c>.
    /// </summary>
    public static IServiceCollection AddPrismRagRuns(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        // Every module that runs workflows asks for the run services; they are registered once.
        if (services.Any(descriptor => descriptor.ServiceType == typeof(WorkflowRunService)))
        {
            return services;
        }

        services.TryAddSingleton(TimeProvider.System);
        services.AddModuleDbContext<AiRuntimeDbContext>();
        services.TryAddSingleton(configuration.GetSection(CheckpointStoreOptions.Section).Get<CheckpointStoreOptions>() ?? new CheckpointStoreOptions());
        services.TryAddSingleton(configuration.GetSection(CheckpointRetentionOptions.Section).Get<CheckpointRetentionOptions>() ?? new CheckpointRetentionOptions());
        services.TryAddSingleton<ICheckpointStore<JsonElement>, PostgresCheckpointStore>();
        services.TryAddSingleton(provider => new NodeCatalog(provider.GetServices<IWorkflowNodeFactory>(), provider.GetServices<IContainerNodeCompiler>()));
        services.TryAddSingleton<WorkflowRunService>();
        services.TryAddSingleton<IWorkflowRunService>(provider => provider.GetRequiredService<WorkflowRunService>());
        services.TryAddSingleton<IWorkflowSource>(provider => provider.GetRequiredService<WorkflowRunService>());
        services.TryAddSingleton<IHostRunObserver>(provider => provider.GetRequiredService<WorkflowRunService>());
        services.TryAddScoped<IRunQueries, RunQueries>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IActiveWorkCounter, ActiveRunCounter>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IWorkflowNodeFactory, DebugSeedNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IIntegrationEventMapper, RunEventMapper>());
        services.AddSingleton<CheckpointRetentionJob>();
        services.AddHostedService(provider => provider.GetRequiredService<CheckpointRetentionJob>());

        // Run completion (WP-6.2): limits, admission, child runs, the effect ledger and the suspension expiry.
        services.TryAddSingleton(configuration.GetSection(RunOptions.Section).Get<RunOptions>() ?? new RunOptions());
        services.TryAddSingleton(configuration.GetSection(RunLimits.Section).Get<RunLimits>() ?? new RunLimits());
        services.TryAddSingleton<IRunAdmission, RunAdmission>();
        services.TryAddSingleton<IChildRunCoordinator, ChildRunCoordinator>();
        services.TryAddSingleton<IRunEffectLedger, PostgresRunEffectLedger>();
        services.AddSingleton<SuspensionExpiryJob>();
        services.AddHostedService(provider => provider.GetRequiredService<SuspensionExpiryJob>());
        return services;
    }
}
