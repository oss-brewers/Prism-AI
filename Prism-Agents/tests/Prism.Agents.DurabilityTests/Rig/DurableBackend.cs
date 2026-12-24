using System.Reflection;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using Prism.Workflows.Messaging.PostgreSql;
using Prism.Workflows.Notifications;
using Prism.Workflows.Persistence;
using Prism.Workflows.Stores.PostgreSql;
using AgentsAuditStore = Prism.Agents.Storage.IAuditStore;
using WorkflowAuditStore = Prism.Workflows.Core.IAuditStore;

namespace Prism.Agents.DurabilityTests.Rig;

/// <summary>The database the processes of a rig share: Prism AI Workflow's stores and Prism-Agents' stores, which each process reaches through
/// its own <see cref="ProcessGate"/> and the case's <see cref="FaultPlan"/>.</summary>
public abstract class DurableBackend : IAsyncDisposable
{
    /// <summary>The services of Prism-Agents a process reaches the database through; every one is gated.</summary>
    protected static readonly Type[] GatedAgentStores =
        [typeof(ISessionStore), typeof(ITenantStore), typeof(AgentsAuditStore), typeof(IFileStore), typeof(IContextItemStore), typeof(IAgentVersionStore), typeof(ITenantDataStore),
         typeof(IManagementReader)];

    public abstract string Name { get; }

    /// <summary>Registers Prism AI Workflow's stores for a process, inside <c>ConfigureServices</c> of the host.</summary>
    public abstract void ConfigureWorkflow(IServiceCollection services, ProcessGate gate, FaultPlan plan);

    /// <summary>Registers Prism-Agents' stores for a process, after <c>AddPrismAgents</c>.</summary>
    public abstract void ConfigureAgents(PrismAgentsBuilder agents, ProcessGate gate, FaultPlan plan);

    public virtual ValueTask DisposeAsync() => ValueTask.CompletedTask;

    /// <summary>Replaces the last registration of a service with a decorator over what it resolves to.</summary>
    protected static void Decorate(IServiceCollection services, Type service, Func<object, object> decorate)
    {
        var original = services.LastOrDefault(d => d.ServiceType == service && !d.IsKeyedService);
        if (original is null)
        {
            return;
        }

        services.RemoveAll(service);
        services.AddSingleton(service, sp => decorate(original.ImplementationInstance ?? original.ImplementationFactory?.Invoke(sp)
            ?? ActivatorUtilities.CreateInstance(sp, original.ImplementationType!)));
    }

    /// <summary>A <see cref="GatedProxy"/> over an object, as the interface <paramref name="service"/>.</summary>
    protected static object Gated(Type service, object inner, ProcessGate gate) =>
        typeof(GatedProxy).GetMethod(nameof(GatedProxy.Create), BindingFlags.Public | BindingFlags.Static)!.MakeGenericMethod(service).Invoke(null, [inner, gate])!;

    /// <summary>Gates the stores of Prism-Agents, the journal and the run store through the plan.</summary>
    protected static void GateAgentStores(IServiceCollection services, ProcessGate gate, FaultPlan plan)
    {
        Decorate(services, typeof(IStepJournal), inner => new FaultInjectingJournal((IStepJournal)inner, plan, gate));
        Decorate(services, typeof(IRunStore), inner => new FaultInjectingRunStore((IRunStore)inner, plan, gate));
        foreach (var store in GatedAgentStores)
        {
            Decorate(services, store, inner => Gated(store, inner, gate));
        }
    }
}

/// <summary>Prism AI Workflow's in-memory stores and Prism-Agents' in-memory stores, held once and shared by the processes of one test process,
/// as the probe of WP-0.6 and the component tier of WP-4.1 have them.</summary>
public sealed class InMemoryBackend : DurableBackend
{
    private readonly ServiceProvider _agents;
    private readonly Dictionary<Type, object> _agentStores;

    public InMemoryBackend()
    {
        Checkpoints = new OverflowCheckpointStore(Blobs);
        var holder = new ServiceCollection().AddLogging();
        holder.AddPrismAgents();
        _agents = holder.BuildServiceProvider();
        _agentStores = new[] { typeof(IRunStore), typeof(IStepJournal) }.Concat(GatedAgentStores).ToDictionary(t => t, _agents.GetRequiredService);
    }

    public override string Name => "in memory";

    public InMemoryInstanceStore Instances { get; } = new();

    public InMemoryEventStore Events { get; } = new();

    public InMemoryApprovalStore Approvals { get; } = new();

    public InMemoryBlobStore Blobs { get; } = new();

    public OverflowCheckpointStore Checkpoints { get; }

    public InMemoryNotificationBus Bus { get; } = new();

    private InMemoryLogStore Logs { get; } = new();

    private InMemoryExternalRequestStore Requests { get; } = new();

    private InMemoryGatePolicyStore GatePolicies { get; } = new();

    private InMemoryAuditStore WorkflowAudit { get; } = new();

    private InMemoryAuditRecordStore AuditRecords { get; } = new();

    public override void ConfigureWorkflow(IServiceCollection services, ProcessGate gate, FaultPlan plan)
    {
        services.AddSingleton(GatedProxy.Create<IInstanceStore>(Instances, gate));
        services.AddSingleton(GatedProxy.Create<IEventStore>(Events, gate));
        services.AddSingleton(GatedProxy.Create<ILogStore>(Logs, gate));
        services.AddSingleton(GatedProxy.Create<IApprovalStore>(Approvals, gate));
        services.AddSingleton(GatedProxy.Create<IExternalRequestStore>(Requests, gate));
        services.AddSingleton(GatedProxy.Create<IGatePolicyStore>(GatePolicies, gate));
        services.AddSingleton(GatedProxy.Create<WorkflowAuditStore>(WorkflowAudit, gate));
        services.AddSingleton(GatedProxy.Create<IAuditRecordStore>(AuditRecords, gate));
        services.AddSingleton(GatedProxy.Create<IBlobStore>(Blobs, gate));
        services.AddSingleton<ICheckpointStore<JsonElement>>(new FaultInjectingCheckpointStore(Checkpoints, plan, gate));
        services.AddSingleton(GatedProxy.Create<ICheckpointMaintenance>(Checkpoints, gate));
        services.AddSingleton(GatedProxy.Create<INotificationBus>(Bus, gate));
    }

    public override void ConfigureAgents(PrismAgentsBuilder agents, ProcessGate gate, FaultPlan plan)
    {
        foreach (var (service, instance) in _agentStores)
        {
            agents.Services.Replace(ServiceDescriptor.Singleton(service, instance));
        }

        GateAgentStores(agents.Services, gate, plan);
    }

    public override async ValueTask DisposeAsync()
    {
        await _agents.DisposeAsync();
        await base.DisposeAsync();
    }
}

/// <summary>One PostgreSQL database of the server, migrated for Prism-Agents (schema <c>prism_agents</c>, reached as the runtime role) and for
/// Prism AI Workflow (schema <c>prism_workflow</c>, reached as the owner): each process connects to it with pools of its own, as a process of a
/// deployment does, with Prism AI Workflow's PostgreSQL stores and messaging registered through the host's <c>ConfigureServices</c>.</summary>
public sealed class PostgreSqlBackend(string ownerConnectionString, string appConnectionString) : DurableBackend
{
    public override string Name => "PostgreSQL";

    public string OwnerConnectionString { get; } = ownerConnectionString;

    public string AppConnectionString { get; } = appConnectionString;

    public override void ConfigureWorkflow(IServiceCollection services, ProcessGate gate, FaultPlan plan)
    {
        services.AddPostgreSqlStores(OwnerConnectionString);
        services.AddPostgreSqlMessaging();
        foreach (var store in PostgreSqlServiceCollectionExtensions.ReplacedServices.Where(t => t != typeof(ICheckpointStore<JsonElement>) && t != typeof(IHostMutex)))
        {
            Decorate(services, store, inner => Gated(store, inner, gate));
        }

        Decorate(services, typeof(ICheckpointStore<JsonElement>), inner => new FaultInjectingCheckpointStore((ICheckpointStore<JsonElement>)inner, plan, gate));
    }

    public override void ConfigureAgents(PrismAgentsBuilder agents, ProcessGate gate, FaultPlan plan)
    {
        agents.AddPostgreSqlStores(configure: o =>
        {
            o.ConnectionString = AppConnectionString;
            o.AllowInsecureTransport = true;
        });
        GateAgentStores(agents.Services, gate, plan);
    }
}
