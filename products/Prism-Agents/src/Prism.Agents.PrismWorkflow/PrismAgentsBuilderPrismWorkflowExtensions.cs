using System.Text.Json;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Prism.Agents.Approvals;
using Prism.Agents.Hosting;
using Prism.Agents.PrismWorkflow;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using Prism.Workflows.Persistence;

namespace Prism.Agents;

/// <summary>Composes the Prism AI Workflow run host into a host of Prism-Agents (design 08, section 3.1; STA-17): one line, inside the host's
/// own process, with no second process and no port.</summary>
public static class PrismAgentsBuilderPrismWorkflowExtensions
{
    /// <summary>Makes Prism AI Workflow the run host: each run becomes an instance of the run graph of its agent's version. In order, it runs
    /// <see cref="PrismWorkflowHostBuilder.ConfigureServices"/>; adds Prism AI Workflow with <c>AddWorkflowHost</c> unless the host has (its
    /// registrations are made with <c>TryAdd</c>, so the host's own win); adds the source of run graphs; routes Prism AI Workflow's audit into
    /// the one audit trail and its events to the run's projection; adds the background services of the process's roles; and registers the run
    /// host. It maps no route: Prism AI Workflow's HTTP interface is not exposed. Settings are bound from <c>Prism:Agents:RunHost:PrismWorkflow</c>
    /// of <paramref name="configuration"/>, and Prism AI Workflow's own from <c>Prism:Workflow</c>.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="configuration">The configuration; none when null.</param>
    /// <param name="configure">What the host sets on Prism AI Workflow, and the roles of this process.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder UsePrismWorkflowHost(this PrismAgentsBuilder builder, IConfiguration? configuration = null, Action<PrismWorkflowHostBuilder>? configure = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var host = new PrismWorkflowHostBuilder();
        configure?.Invoke(host);
        var services = builder.Services;

        // 1. What the host registers on Prism AI Workflow itself, first, so that AddWorkflowHost leaves it in place.
        foreach (var registration in host.Services)
        {
            registration(services);
        }

        // The settings of this host, validated at start-up.
        var options = services.AddOptions<PrismWorkflowRunHostOptions>();
        if (configuration is not null)
        {
            options.Bind(configuration.GetSection(PrismWorkflowRunHostOptions.SectionName));
            if (configuration[PrismWorkflowRunHostOptions.VersionGraceKey] is { Length: > 0 })
            {
                options.Configure(o => o.VersionGrace = configuration.GetValue<TimeSpan>(PrismWorkflowRunHostOptions.VersionGraceKey));
            }
        }

        services.TryAddEnumerable(ServiceDescriptor.Singleton<IValidateOptions<PrismWorkflowRunHostOptions>, PrismWorkflowRunHostOptionsValidator>());
        options.ValidateOnStart();

        // 2. Prism AI Workflow, in this process, unless the host added it: an application with business workflows of its own shares one
        // runtime, one dispatcher and one approval queue with its agents. Its replica is this process, and its drain this host's grace.
        var workflow = services.Any(d => d.ServiceType == typeof(IInstanceLauncher)) ? new WorkflowHostBuilder(services) : services.AddWorkflowHost(configuration);
        services.AddOptions<WorkflowHostOptions>().Configure<IOptions<PrismWorkflowRunHostOptions>>((o, mine) =>
        {
            o.Drain.GraceSeconds = Math.Max(1, (int)Math.Ceiling(mine.Value.DrainGrace.TotalSeconds));
            foreach (var change in host.Workflow)
            {
                change(o);
            }
        });
        services.AddOptions<WorkflowHostOptions>().PostConfigure<IOptions<PrismWorkflowRunHostOptions>>((o, mine) => o.ReplicaId ??= RunGraphServices.HostInstanceOf(mine.Value));

        // 3. The run graphs, resolved from the agent catalogue when Prism AI Workflow asks (design 08, section 3.9).
        workflow.AddWorkflowSource<AgentRunWorkflowSource>();

        // A claim given back because this process does not hold the run's version uses up no attempt of the instance, so that two builds can
        // share the instances during a rolling upgrade (STO-7; WP-9.3).
        Decorate<IInstanceStore>(services, (sp, inner) => new VersionElsewhereInstanceStore(inner ?? throw new InvalidOperationException("Prism AI Workflow registered no instance store.")));

        // The checkpoints, sealed with the SHA-256 of their payload and read with a fall-back to the previous one when they cannot be read
        // (design 08, section 3.4; STA-9; WP-4.13): over whatever store Prism AI Workflow keeps them in.
        Decorate<ICheckpointStore<JsonElement>>(services, (sp, inner) => new CorruptCheckpointHandler(inner ?? sp.GetRequiredService<OverflowCheckpointStore>(),
            sp.GetService<ILogger<CorruptCheckpointHandler>>()));

        // 4. Prism AI Workflow's audit into the one audit trail (design 09, section 8).
        Decorate<IAuditStore>(services, (sp, inner) => new SuiteAuditStore(inner ?? new InMemoryAuditStore(), sp, sp.GetService<ILogger<SuiteAuditStore>>()));

        // 5. The events this process stores reach the run's projection (design 08, section 3.6).
        Decorate<INotificationSink>(services, (sp, inner) => new RunEventObserver(inner ?? new DirectNotificationSink(sp.GetRequiredService<IEventStore>(), sp.GetService<Prism.Workflows.Abstractions.INotificationBus>()),
            sp.GetRequiredService<RunProjectionQueue>()));

        // 6. The background services of the process's roles. A Worker executes runs; a Starter drains the runs it claimed directly. Retention
        // is left off, and so are domain events, which runs do not use.
        workflow.AddBackgroundServices(s =>
        {
            s.None();
            s.Dispatcher = s.ApprovalExpiry = host.Role.HasFlag(RunHostRole.Worker);
        });
        if (!host.Role.HasFlag(RunHostRole.Worker))
        {
            services.AddHostedService<StarterShutdownHook>();
        }

        // 7. The run host and what its run graph reaches.
        services.TryAddSingleton(new PrismWorkflowHostRole(host.Role));
        services.TryAddSingleton<SuspendRequests>();
        services.TryAddSingleton(sp => new RunCursorFormat(sp.GetServices<IRunCursorUpgrader>()));
        services.TryAddSingleton<RunGraphServices>();
        services.TryAddSingleton<RunProjectionQueue>();
        services.TryAddSingleton<RunProjector>();
        services.AddHostedService<RunProjectionService>();
        services.TryAddSingleton<QuestionExpirySweep>();
        services.AddHostedService(sp => sp.GetRequiredService<QuestionExpirySweep>());
        services.TryAddSingleton<ParkedRunWakeSweep>();
        services.AddHostedService(sp => sp.GetRequiredService<ParkedRunWakeSweep>());
        services.AddHostedService<AgentVersionReporter>();
        services.Replace(ServiceDescriptor.Singleton<IRunHost, PrismWorkflowRunHost>());

        // 8. The queue of approvals and a tenant's policy in Prism AI Workflow's gate configuration (design 08, sections 4.2 and 4.5; WP-4.7,
        // WP-4.9): the policy of a subject with no stored gate falls back to the tenant's settings.
        services.TryAddSingleton<IApprovalQueueSource>(sp => new ApprovalQueueSource(sp));
        Decorate<IApprovalPolicyOverrides>(services, (sp, inner) => new GatePolicyOverrides(sp, inner));

        // 9. Agents as nodes of business workflows (design 08, section 7; WP-4.14): an instance that waits on an agent node's port is answered
        // when the node's run ends, and an instance cancelled or stopped cancels the runs it started.
        services.TryAddSingleton<AgentNodeLinker>();
        services.AddHostedService<AgentNodeService>();
        services.TryAddEnumerable(ServiceDescriptor.Singleton<IRunLifecycleHandler, AgentNodeRunEnded>());
        Decorate<INotificationSink>(services, (sp, inner) => new AgentNodeObserver(inner!, sp.GetRequiredService<AgentNodeLinker>()));
        return builder;
    }

    /// <summary>Makes Prism AI Workflow the run host, with what the host sets on it; see the overload with a configuration.</summary>
    /// <param name="builder">The builder of <c>AddPrismAgents</c>.</param>
    /// <param name="configure">What the host sets on Prism AI Workflow, and the roles of this process.</param>
    /// <returns>The builder.</returns>
    public static PrismAgentsBuilder UsePrismWorkflowHost(this PrismAgentsBuilder builder, Action<PrismWorkflowHostBuilder> configure) =>
        builder.UsePrismWorkflowHost(configuration: null, configure ?? throw new ArgumentNullException(nameof(configure)));

    // Replaces the registration of a service with a decorator over it; the inner one is what was registered, or null for none.
    private static void Decorate<TService>(IServiceCollection services, Func<IServiceProvider, TService?, TService> decorate)
        where TService : class
    {
        var existing = services.LastOrDefault(d => d.ServiceType == typeof(TService));
        services.RemoveAll<TService>();
        services.AddSingleton(sp => decorate(sp, existing is null ? null : (TService)Resolve(sp, existing)));
    }

    private static object Resolve(IServiceProvider services, ServiceDescriptor descriptor) =>
        descriptor.ImplementationInstance ?? descriptor.ImplementationFactory?.Invoke(services)
        ?? ActivatorUtilities.CreateInstance(services, descriptor.ImplementationType!);
}
