using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Prism.Agents;
using Prism.Studio.Artefacts;
using Prism.Studio.Extensions;
using Prism.Studio.Nodes;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Runtime;

/// <summary>What the runtime pack is composed of (L05, section 1).</summary>
public sealed class StudioRuntimeBuilder
{
    internal StudioRuntimeBuilder(IServiceCollection services) => Services = services;

    /// <summary>The host's services.</summary>
    public IServiceCollection Services { get; }

    internal bool HasReader { get; private set; }

    internal Infrastructure.Http.OutboundHttpOptions Outbound { get; } = new();

    /// <summary>Changes the limits of the tools' outbound calls (STU-SEC-3): the private hosts allowed, the time, the redirects, the answer's size.</summary>
    public StudioRuntimeBuilder ConfigureOutbound(Action<Infrastructure.Http.OutboundHttpOptions> configure)
    {
        ArgumentNullException.ThrowIfNull(configure);
        configure(Outbound);
        return this;
    }

    /// <summary>Reads published artefacts from Studio's schema, on the host's data source, through the cache; and keeps there what a run
    /// writes of its own: its effects, its timers, its passages and its files (<see cref="Flows.PostgreSqlRunBlobStore"/>), so that none is lost
    /// with the process.</summary>
    public StudioRuntimeBuilder UsePostgreSqlArtefacts(Action<ArtefactCacheOptions>? configure = null)
    {
        var options = new ArtefactCacheOptions();
        configure?.Invoke(options);
        Services.TryAddSingleton<StudioDataSource>();
        Services.TryAddSingleton<PostgreSqlArtifactReader>();
        Services.TryAddSingleton<Effects.IRunEffectLedger, PostgreSqlRunEffectLedger>();
        Services.TryAddSingleton<Effects.IRuntimeTimerStore, PostgreSqlRuntimeTimerStore>();
        Services.TryAddSingleton<Planes.IRunPassages, PostgreSqlRunPassages>();
        Services.TryAddSingleton(TimeProvider.System);
        Services.TryAddSingleton<Nodes.Execution.IRunBlobStore, Flows.PostgreSqlRunBlobStore>();
        return UseArtefacts(sp => sp.GetRequiredService<PostgreSqlArtifactReader>(), options);
    }

    /// <summary>Reads published artefacts from a reader of the host's, through the cache: for a test, or a reader of an extension.</summary>
    public StudioRuntimeBuilder UseArtefacts(Func<IServiceProvider, IPublishedArtifactReader> reader, ArtefactCacheOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(reader);
        Services.RemoveAll<IPublishedArtifactReader>();
        Services.AddSingleton<IPublishedArtifactReader>(sp => new CachingArtifactReader(reader(sp), sp.GetRequiredService<TimeProvider>(), options));
        HasReader = true;
        return this;
    }

    /// <summary>Adds what an extension package brings: tool sources, guardrails, templates.</summary>
    public StudioRuntimeBuilder AddPlugin(IStudioPlugin plugin)
    {
        ArgumentNullException.ThrowIfNull(plugin);
        plugin.Register(new StudioPluginBuilder(Services));
        return this;
    }
}

/// <summary>The registration of the runtime pack.</summary>
public static class StudioRuntimeServiceCollectionExtensions
{
    /// <summary>Registers the runtime pack: the agent source and its builders, over the reader the configuration chooses. A host without a reader
    /// fails at start, naming what is missing (L05, section 1).</summary>
    public static IServiceCollection AddPrismStudioRuntime(this IServiceCollection services, Action<StudioRuntimeBuilder> configure)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configure);
        var builder = new StudioRuntimeBuilder(services);
        configure(builder);
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(sp => new BuiltDefinitionCache(sp.GetRequiredService<TimeProvider>()));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IAgentPlanBuilder, AgentPlanBuilderV1>());
        services.TryAddSingleton(new Infrastructure.Http.GuardedHttpClientFactory(builder.Outbound));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IToolSource, Tools.BuiltinToolSource>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IToolSource, Tools.HttpToolSource>(sp => new Tools.HttpToolSource(sp.GetRequiredService<Infrastructure.Http.GuardedHttpClientFactory>())));
        services.TryAddSingleton<Tools.ToolSourceRegistry>();
        foreach (var factory in new IGuardrailFactory[] { new Guardrails.PiiMaskFactory(), new Guardrails.PatternBlockFactory(), new Guardrails.LengthLimitFactory(),
                     new Guardrails.OutputSchemaFactory(), new Guardrails.TopicAllowFactory(), new Guardrails.InjectionDetectFactory() })
        {
            services.TryAddEnumerable(ServiceDescriptor.Singleton<IGuardrailFactory>(factory));
        }

        services.TryAddSingleton<Guardrails.GuardrailRegistry>();
        services.TryAddSingleton<Secrets.ResolvedSecrets>();
        services.TryAddSingleton<Secrets.ISecretReader>(sp => sp.GetService<Prism.Gateway.Hosting.ISecretProvider>() is { } provider
            ? new Secrets.SecretReader(provider, sp.GetRequiredService<Secrets.ResolvedSecrets>())
            : new Secrets.MissingSecretReader());
        AddRedactor(services);
        services.TryAddSingleton<AgentPlanBuilders>();
        services.TryAddSingleton<ArtefactReadMonitor>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Infrastructure.Health.ISystemHealthContributor, ArtefactReadHealth>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Infrastructure.Health.IDeploymentHealthContributor, ArtefactReadHealth>());
        services.TryAddSingleton<StudioAgentSource>();
        services.AddSingleton<IAgentDefinitionSource>(sp => sp.GetRequiredService<StudioAgentSource>());

        // Flows (T7.2): the node pack, the builders of flow plans, and the source Prism AI Workflow asks for published flows.
        services.AddStudioNodes();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Flows.IFlowPlanBuilder, Flows.FlowPlanBuilderV1>());
        services.TryAddSingleton<Flows.FlowPlanBuilders>();
        services.TryAddSingleton<Flows.FlowPlanCache>();
        services.TryAddSingleton<Flows.StudioWorkflowSource>();
        services.AddSingleton<Prism.Workflows.Abstractions.IWorkflowDefinitionSource>(sp => sp.GetRequiredService<Flows.StudioWorkflowSource>());
        AddCompositeNodes(services);
        services.AddSingleton(new StudioRuntimeComposition(builder.HasReader));
        services.AddHostedService<StudioRuntimeValidation>();
        return services;
    }

    // The composite nodes (T7.3, T7.4): agent over Prism-Agents' node; approval as a gate of Prism AI Workflow; subflow, delay and wait-event,
    // whose waits the linker answers; an iteration's children as instances. What needs Prism AI Workflow is added only where the host has it, which it registers before the runtime pack.
    private static void AddCompositeNodes(IServiceCollection services)
    {
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Nodes.Execution.IWorkflowNodeFactory, Flows.AgentNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Nodes.Execution.IContainerNodeCompiler, Flows.AgentNodeCompiler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Nodes.Execution.IWorkflowNodeFactory, Flows.ApprovalNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Nodes.Execution.IContainerNodeCompiler, Flows.ApprovalNodeCompiler>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Nodes.Execution.IWorkflowNodeFactory, Flows.ToolNodeFactory>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<Nodes.Execution.IContainerNodeCompiler, Flows.ToolNodeCompiler>());

        // The effects of the nodes that change something outside the run (T7.5), each through the component that owns it.
        services.TryAddSingleton<Effects.IRunEffectLedger, Flows.InMemoryRunEffectLedger>();
        services.TryAddSingleton<Nodes.Execution.IRunEffectLedger>(sp => new Flows.RunEffectLedgerAdapter(sp.GetRequiredService<Effects.IRunEffectLedger>()));
        services.TryAddSingleton<Nodes.Execution.IRunBlobStore, Flows.InMemoryRunBlobStore>();
        services.TryAddSingleton<Flows.IFlowHostPolicy, Flows.AnyHostPolicy>();
        services.TryAddSingleton<Nodes.Execution.INodeHttp, Flows.GuardedNodeHttp>();
        services.TryAddSingleton<Nodes.Execution.INodeSandbox, Flows.AgentsNodeSandbox>();
        if (services.Any(d => d.ServiceType == typeof(Prism.Gateway.IModelGateway)))
        {
            services.TryAddSingleton<Nodes.Execution.INodeModels, Flows.GatewayNodeModels>();
        }

        services.AddOptions<Flows.FlowWaitOptions>();
        services.TryAddSingleton<Effects.IRuntimeTimerStore, Flows.InMemoryRuntimeTimerStore>();
        if (!services.Any(d => d.ServiceType == typeof(Prism.Workflows.Api.IInstanceLauncher)))
        {
            return;
        }

        services.TryAddSingleton<Flows.FlowWaitLinker>();
        services.TryAddSingleton<Nodes.Execution.INodeTimers, Flows.NodeTimers>();
        services.TryAddSingleton<Nodes.Execution.ISubflowLauncher, Flows.SubflowLauncher>();
        services.TryAddSingleton<Nodes.Execution.IChildRunCoordinator, Flows.InstanceChildRunCoordinator>();
        services.TryAddSingleton<Flows.IFlowEvents, Flows.FlowEvents>();
        var existing = services.LastOrDefault(d => d.ServiceType == typeof(Prism.Workflows.Core.INotificationSink));
        services.RemoveAll<Prism.Workflows.Core.INotificationSink>();
        services.AddSingleton<Prism.Workflows.Core.INotificationSink>(sp => new Flows.FlowWaitObserver(
            existing is null
                ? new Prism.Workflows.Core.DirectNotificationSink(sp.GetRequiredService<Prism.Workflows.Core.IEventStore>(), sp.GetService<Prism.Workflows.Abstractions.INotificationBus>())
                : (Prism.Workflows.Core.INotificationSink)Resolve(sp, existing),
            sp.GetRequiredService<Flows.FlowWaitLinker>()));
        services.AddHostedService<Flows.FlowWaitService>();
        services.TryAddSingleton<Flows.FlowEventSubscriptions>();
        services.AddHostedService(sp => sp.GetRequiredService<Flows.FlowEventSubscriptions>());
    }

    private static object Resolve(IServiceProvider services, ServiceDescriptor descriptor) =>
        descriptor.ImplementationInstance ?? descriptor.ImplementationFactory?.Invoke(services) ?? ActivatorUtilities.CreateInstance(services, descriptor.ImplementationType!);

    // Prism-Agents redacts stored content with its IRedactor: Studio's goes first, and the host's, when it registered one before, after it.
    private static void AddRedactor(IServiceCollection services)
    {
        var existing = services.LastOrDefault(d => d.ServiceType == typeof(Prism.Agents.Security.IRedactor));
        if (existing is not null)
        {
            services.Remove(existing);
        }

        services.AddSingleton<Prism.Agents.Security.IRedactor>(sp => new Secrets.StudioSecretRedactor(sp.GetRequiredService<Secrets.ResolvedSecrets>(),
            existing is null ? null : (Prism.Agents.Security.IRedactor)(existing.ImplementationInstance ?? existing.ImplementationFactory?.Invoke(sp)
                ?? ActivatorUtilities.CreateInstance(sp, existing.ImplementationType!))));
    }
}

/// <summary>What the composition chose, for the start-up validation.</summary>
internal sealed record StudioRuntimeComposition(bool HasReader);

/// <summary>Fails the host at start when the runtime pack is incomplete, with the name of what is missing (L05, section 1).</summary>
internal sealed class StudioRuntimeValidation(StudioRuntimeComposition composition, IServiceProvider services) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken)
    {
        var missing = new List<string>();
        if (!composition.HasReader || services.GetService<IPublishedArtifactReader>() is null)
        {
            missing.Add("no reader of published artefacts: call UsePostgreSqlArtefacts or UseArtefacts in AddPrismStudioRuntime");
        }

        return missing.Count == 0 ? Task.CompletedTask : throw new InvalidOperationException("The Studio runtime is incomplete: " + string.Join("; ", missing) + ".");
    }

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}
