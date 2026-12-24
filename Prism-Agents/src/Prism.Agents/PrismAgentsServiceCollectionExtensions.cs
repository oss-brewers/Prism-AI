using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using Prism.Agents.Audit;
using Prism.Agents.Configuration;
using Prism.Agents.Definition;
using Prism.Agents.Hosting;
using Prism.Agents.Hosting.InProcess;
using Prism.Agents.Management;
using Prism.Agents.Net;
using Prism.Agents.Runtime;
using Prism.Agents.Security;
using Prism.Agents.Storage;
using Prism.Agents.Storage.InMemory;
using Prism.Agents.Tenancy;

namespace Prism.Agents;

/// <summary>Adds Prism-Agents to a host's services (design 01, section 6; PLT-6).</summary>
public static class PrismAgentsServiceCollectionExtensions
{
    /// <summary>Adds the engine of Prism-Agents. Its settings are bound from <c>Prism:Agents</c> of the configuration given, then changed by
    /// <paramref name="configure"/>, and validated when the host starts. A default is registered only where the host registered nothing of
    /// its own, before or after this call. Calling it again adds the configuration and changes, and nothing else.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="configuration">The configuration to bind <c>Prism:Agents</c> from; none when null.</param>
    /// <param name="configure">Changes to the settings, applied after the configuration.</param>
    /// <returns>The builder that adapters attach to.</returns>
    public static PrismAgentsBuilder AddPrismAgents(this IServiceCollection services, IConfiguration? configuration = null, Action<PrismAgentsOptions>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        var options = services.AddOptions<PrismAgentsOptions>();
        if (configuration is not null)
        {
            options.Bind(configuration.GetSection(PrismAgentsOptions.SectionName));
        }

        if (configure is not null)
        {
            options.Configure(configure);
        }

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<PrismAgentsOptions>, PrismAgentsOptionsValidator>());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, PrismAgentsStartupCheck>());

        // The stores: in memory unless the host registered its own (design 02, section 11; DX-1). The six share one state per provider.
        var stores = new InMemoryStoreHolder();
        services.TryAddSingleton<IRunStore>(sp => stores.Get(sp).Runs);
        services.TryAddSingleton<IStepJournal>(sp => stores.Get(sp).Journal);
        services.TryAddSingleton<ISessionStore>(sp => stores.Get(sp).Sessions);
        services.TryAddSingleton<ITenantStore>(sp => stores.Get(sp).Tenants);
        services.TryAddSingleton<IAuditStore>(sp => stores.Get(sp).Audit);
        services.TryAddSingleton<IFileStore>(sp => stores.Get(sp).Files);
        services.TryAddSingleton<IContextItemStore>(sp => stores.Get(sp).ContextItems);
        services.TryAddSingleton<IAgentVersionStore, InMemoryAgentVersionStore>();
        services.TryAddSingleton<ITenantDataStore>(sp => stores.Get(sp).Data);
        services.TryAddSingleton<IManagementReader>(sp => stores.Get(sp).Management);
        services.TryAddSingleton<IDeploymentLock, ProcessDeploymentLock>();

        // The outbound guard: the one way to a client for a destination a model, a tool or a tenant chose (design 06, section 8; SEC-11).
        services.TryAddSingleton<IGuardedHttpClientFactory>(sp => new GuardedHttpClientFactory(sp.GetRequiredService<IOptions<PrismAgentsOptions>>()));

        // The source registries of runs, and the tokens their requests carried, held in memory until each run ends (design 07, sections 6.3 and
        // 6.6; WP-5.5, WP-5.7).
        services.TryAddSingleton<Knowledge.ISourceRegistries>(sp => new Knowledge.SourceRegistries(sp.GetRequiredService<IContextItemStore>(), sp.GetRequiredService<TimeProvider>()));
        services.TryAddSingleton<Security.IRunTokens>(new Security.RunUserTokens());
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRunLifecycleHandler, Knowledge.SourceRegistries>(sp =>
            sp.GetRequiredService<Knowledge.ISourceRegistries>() as Knowledge.SourceRegistries ?? new Knowledge.SourceRegistries(sp.GetRequiredService<IContextItemStore>(), sp.GetRequiredService<TimeProvider>())));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRunLifecycleHandler, Security.RunUserTokens>(sp => sp.GetRequiredService<Security.IRunTokens>() as Security.RunUserTokens ?? new Security.RunUserTokens()));

        // The catalogue, the tenant resolver the settings imply, and the runner (design 04, sections 2.2 and 4; design 09, section 1).
        services.TryAddSingleton<IAgentCatalog, AgentCatalog>();
        services.TryAddSingleton<ITenantResolver, OptionsTenantResolver>();
        services.TryAddSingleton<IAgentRunner, AgentRunner>();

        // The run reader and controls a caller reaches, each behind the authorisation gate; the authorizer grants nothing until the host
        // registers its own (design 04, section 11; design 09, section 6).
        services.TryAddSingleton<IPermissionAuthorizer, DenyAllAuthorizer>();
        services.TryAddSingleton<IPermissionGate>(sp => new PermissionGate(CallerAccess.Of(sp).Gate));
        services.TryAddSingleton<IRunReader>(sp => new RunReader(CallerAccess.Of(sp), sp.GetRequiredService<IRunStore>(), sp.GetRequiredService<IStepJournal>(),
            sp.GetRequiredService<ISessionStore>(), sp.GetRequiredService<IRunHost>(), sp.GetService<Microsoft.Extensions.Logging.ILogger<RunReader>>())
        {
            Sources = sp.GetService<Knowledge.ISourceRegistries>(),
        });
        services.TryAddSingleton<IRunControl>(sp => new RunControl(CallerAccess.Of(sp), sp.GetRequiredService<IRunStore>(), sp.GetRequiredService<IStepJournal>(),
            sp.GetRequiredService<IRunHost>(), sp.GetRequiredService<IAgentCatalog>(), sp.GetRequiredService<TimeProvider>(), sp.GetRequiredService<IAuditWriter>()));

        // A tenant's approval policy, from its settings unless a run host keeps its own; the queue of approvals for a host that stores them
        // (design 08, sections 4.2 and 4.5; WP-4.7, WP-4.9).
        services.TryAddSingleton<Approvals.IApprovalPolicyOverrides>(sp => new Approvals.TenantSettingsApprovalOverrides(sp));
        services.TryAddSingleton<Approvals.IApprovalQueue>(sp => new Approvals.ApprovalQueue(CallerAccess.Of(sp), sp.GetRequiredService<IRunHost>(), sp.GetService<Approvals.IApprovalQueueSource>()));

        // The audit trail: the writer port of every audited action, and the reader a caller reaches behind the gate (design 09, sections 8.1 and
        // 8.3; WP-3.8).
        services.TryAddSingleton<IAuditWriter>(sp => new AuditWriter(sp.GetRequiredService<IAuditStore>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<AuditWriter>>()));
        services.TryAddSingleton<IAuditReader>(sp => new AuditReader(CallerAccess.Of(sp).Gate, sp.GetRequiredService<IAuditStore>(),
            sp.GetRequiredService<IAuditWriter>(), sp.GetRequiredService<TimeProvider>()));

        // Tenant administration, over the settings in effect that the runner, the sandbox policy and the secret cache share (design 09, sections
        // 2, 5, 6 and 7; design 10, section 2).
        // Every member is behind the authorisation gate (WP-3.6); a tenant's life, retention and deletion are WP-3.10's, and the retention service
        // runs in this process when Prism:Agents:Retention:Interval is set.
        services.TryAddSingleton<ITenantAdministration>(TenantAdministration.Of);
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, Lifecycle.RetentionHostedService>());

        // The tool pipeline's entry for a call that does not come from the model (design 06, section 11): the same screening and execution.
        services.TryAddSingleton<Prism.Agents.Tools.IToolCallPipeline>(sp => new Prism.Agents.Tools.Pipeline.ToolCallPipeline(sp));

        // The stepper that run hosts advance runs with (design 08, section 1). It keeps no state between two calls, and streams the model's
        // answer where the models of a step can, so that its deltas reach the caller as events (design 04, section 7.2).
        services.TryAddSingleton<IRunStepper>(sp => new RunStepper(sp, sp.GetRequiredService<IStepJournal>(), sp.GetRequiredService<ISessionStore>(),
            sp.GetRequiredService<ITenantStore>(), sp.GetRequiredService<IAgentCatalog>(), sp.GetRequiredService<TimeProvider>())
        {
            Streaming = true,
        });

        // The seam through which a run host ends a run that no step's commit ends (design 08, section 1; WP-4.1).
        services.TryAddSingleton<IRunEndWriter>(sp => new RunEndWriter(sp, sp.GetRequiredService<IRunStore>(), sp.GetRequiredService<IStepJournal>(),
            sp.GetRequiredService<IAgentCatalog>(), sp.GetRequiredService<TimeProvider>()));

        // The run host: in process unless the host registered its own, such as Prism AI Workflow's (design 08, sections 2 and 3). Its lifetime
        // service stops it with the application.
        services.TryAddSingleton<IRunHost>(sp => new InProcessRunHost(sp.GetRequiredService<IRunStepper>(), sp.GetRequiredService<IRunStore>(),
            sp.GetRequiredService<IStepJournal>(), sp.GetRequiredService<IOptions<PrismAgentsOptions>>(), sp.GetRequiredService<TimeProvider>(),
            sp.GetService<Microsoft.Extensions.Logging.ILoggerFactory>(), sp));
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IHostedService, InProcessRunHostLifetime>());
        return new PrismAgentsBuilder(services);
    }

    /// <summary>Adds the engine of Prism-Agents with settings given in code, such as <c>o =&gt; o.Tenancy.SingleTenant()</c>.</summary>
    /// <param name="services">The host's services.</param>
    /// <param name="configure">The settings.</param>
    /// <returns>The builder that adapters attach to.</returns>
    public static PrismAgentsBuilder AddPrismAgents(this IServiceCollection services, Action<PrismAgentsOptions> configure) =>
        services.AddPrismAgents(configuration: null, configure ?? throw new ArgumentNullException(nameof(configure)));
}
