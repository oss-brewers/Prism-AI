using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Extensions.DependencyInjection;
using Prism.Studio.Artefacts;
using Prism.Studio.Nodes.Execution;
using Prism.Studio.Plans;
using Prism.Studio.Telemetry;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace Prism.Studio.Runtime.Flows;

/// <summary>Supplies Prism AI Workflow with flows that exist as published artefacts (T7.2; L05, section 4): null for a lookup without a version,
/// for a tenant that is not a workspace, for an unknown artefact and for a schema this runtime cannot build; the store's failure is let through,
/// which Prism AI Workflow treats as "cannot say right now". A version <c>&lt;version&gt;:&lt;container&gt;</c> is the body of a container of that
/// version, which an iteration's items run as child instances.</summary>
public sealed class StudioWorkflowSource(IPublishedArtifactReader artefacts, FlowPlanBuilders builders, FlowPlanCache plans, ArtefactReadMonitor? monitor = null)
    : IWorkflowDefinitionSource
{
    /// <summary>The reader's name, as the instrument <c>prism.studio.artefact.reads</c> carries it.</summary>
    public const string Reader = "workflows";

    /// <inheritdoc />
    public async ValueTask<ResolvedWorkflow?> FindAsync(WorkflowLookup lookup, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        if (lookup.Version is not { Length: > 0 } version || !WorkspaceId.TryParse(lookup.TenantId, out var workspace) || !ArtefactNames.IsValidName(lookup.Name))
        {
            return null;
        }

        var (artefactVersion, _) = ItemBodies.Parse(version);
        using var span = StudioTelemetry.Start(StudioTelemetry.Runtime, "studio.runtime.build");
        span?.SetTag(StudioTelemetry.TenantAttribute, workspace.Value);
        span?.SetTag("prism.studio.artefact.kind", "workflow");
        span?.SetTag("prism.studio.artefact.name", lookup.Name);
        span?.SetTag("prism.studio.artefact.version", version);
        PublishedArtefact? artefact;
        try
        {
            artefact = await artefacts.FindAsync(workspace, new ArtefactRef(ArtefactKind.Workflow, lookup.Name, artefactVersion), cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            monitor?.Record(Reader, ok: false);
            span.Fail(exception.GetType().Name);
            throw;
        }

        monitor?.Record(Reader, ok: true);
        if (artefact is null || builders.For(artefact.Schema) is not { } builder)
        {
            span?.SetTag("prism.studio.outcome", "not_found");
            return null;
        }

        var plan = plans.Get(artefact);
        StudioInstruments.ArtefactReads.Add(1, new KeyValuePair<string, object?>(StudioInstruments.ReaderAttribute, Reader));
        return new ResolvedWorkflow(new StudioFlowDefinition(artefact, plan, version, builder)) { TenantId = workspace.Value };
    }
}

/// <summary>A published flow as Prism AI Workflow runs it (L05, section 4): its context and result are the run's input and the flow's output;
/// a failure whose code is <c>node.transient</c> asks for a retry of the instance, every other is a dead stop, a node's own error policy having
/// run already.</summary>
public sealed class StudioFlowDefinition(PublishedArtefact artefact, FlowPlan plan, string version, IFlowPlanBuilder builder)
    : IWorkflowDefinition<JsonElement, JsonElement>, INotifyingWorkflow
{
    /// <inheritdoc />
    public string Name => artefact.Ref.Name;

    /// <inheritdoc />
    public string Version => version;

    /// <inheritdoc />
    public NotificationPolicy Notifications { get; } = new() { LogAgentUpdates = true };

    /// <inheritdoc />
    public FailureDisposition Classify(WorkflowFailure failure) => FlowFailures.Classify(failure);

    /// <inheritdoc />
    public ValueTask<Workflow> BuildAsync(WorkflowBuildContext context, CancellationToken cancellationToken) =>
        builder.BuildAsync(artefact, plan, version, context, cancellationToken);
}

/// <summary>How a flow's failure is classified (L05, section 4).</summary>
public static class FlowFailures
{
    /// <summary>Retry for a transient node failure, anywhere in the exception's causes; a dead stop for every other.</summary>
    public static FailureDisposition Classify(WorkflowFailure failure)
    {
        ArgumentNullException.ThrowIfNull(failure);
        for (var exception = failure.Exception; exception is not null; exception = exception.InnerException)
        {
            if (NodeExecutor.CodeOf(exception) == RunLimits.TransientFailureCode)
            {
                return FailureDisposition.Retry;
            }
        }

        return FailureDisposition.DeadStop;
    }
}

/// <summary>Builds the workflow of a flow plan of one schema for an instance (L05, section 4.1).</summary>
public interface IFlowPlanBuilder
{
    /// <summary>The plan schema it builds, such as <c>prism.studio/flow/1</c>.</summary>
    string Schema { get; }

    /// <summary>The workflow of a plan for an instance.</summary>
    ValueTask<Workflow> BuildAsync(PublishedArtefact artefact, FlowPlan plan, string version, WorkflowBuildContext context, CancellationToken cancellationToken);
}

/// <summary>The builders of flow plans, by schema.</summary>
public sealed class FlowPlanBuilders(IEnumerable<IFlowPlanBuilder> builders)
{
    private readonly Dictionary<string, IFlowPlanBuilder> _bySchema = builders.ToDictionary(b => b.Schema, StringComparer.Ordinal);

    /// <summary>The builder of a schema; null when this runtime cannot build it.</summary>
    public IFlowPlanBuilder? For(string schema) => _bySchema.GetValueOrDefault(schema);
}

/// <summary>The builder of <c>prism.studio/flow/1</c>: the run from the instance, the host's attacher, and the pack's wiring.</summary>
public sealed class FlowPlanBuilderV1(FlowWiring wiring, IServiceProvider services) : IFlowPlanBuilder
{
    /// <inheritdoc />
    public string Schema => FlowPlan.Schema;

    /// <inheritdoc />
    public async ValueTask<Workflow> BuildAsync(PublishedArtefact artefact, FlowPlan plan, string version, WorkflowBuildContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(artefact);
        ArgumentNullException.ThrowIfNull(context);
        var run = await RunActivation.FromInstanceAsync(context, artefact, plan, services, cancellationToken);
        var limited = new LimitedServices(services, FlowLimits.Of(plan.Limits, services.GetService<RunLimits>()));
        return wiring.Wire(plan, version, artefact.Workspace, limited, run, new HostAttacher(context)).Workflow;
    }

    // The host's services, with the plan's limits over the deployment's.
    private sealed class LimitedServices(IServiceProvider inner, RunLimits limits) : IServiceProvider
    {
        public object? GetService(Type serviceType) => serviceType == typeof(RunLimits) ? limits : inner.GetService(serviceType);
    }
}

/// <summary>The run a flow's instance is (L05, section 4.1): its identifier is the instance's idempotency key, which the app runner sets to the
/// run's; an instance started otherwise is a run of its own id. Its depth is its input's, which a subflow sets one deeper than its parent's
/// (T7.3). The environment's values come from the host's source when it has one.</summary>
public static class RunActivation
{
    /// <summary>The run of an instance.</summary>
    public static async ValueTask<RunActivationContext> FromInstanceAsync(WorkflowBuildContext context, PublishedArtefact artefact, FlowPlan plan, IServiceProvider services,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(artefact);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(services);
        var instances = context.Services?.GetService<IInstanceStore>() ?? services.GetService<IInstanceStore>();
        var instance = instances is null ? null : await instances.GetAsync(context.InstanceId, cancellationToken);
        var run = new RunId(instance?.IdempotencyKey is { Length: > 0 } key ? key : context.InstanceId);
        var input = instance?.ContextJson is { } json ? AgentRunInput.From(JsonElement.Parse(json)) : new AgentRunInput();
        var environment = services.GetService<IEnvironmentVariableSource>() is { } source
            ? await source.ResolveAsync(artefact.Ref, artefact.Workspace, plan.Variables.Environment, cancellationToken)
            : EnvironmentVariables.Empty;
        return new RunActivationContext(run, artefact.Workspace, environment) { Workflow = artefact.Ref, InstanceId = context.InstanceId, Depth = input.Depth };
    }
}

/// <summary>Attaches a flow's executors to Prism AI Workflow (L05, section 4.1): a step that does work as a node a tenant's gate policy can
/// apply to; plumbing, and an approval node's own executor, as an ungated node; a request port as a raw node.</summary>
public sealed class HostAttacher(WorkflowBuildContext context) : IExecutorAttacher
{
    /// <summary>The build context of the instance, which a composite node such as an agent builds its parts on.</summary>
    public WorkflowBuildContext Context => context;

    /// <inheritdoc />
    public ExecutorBinding Attach(Executor executor, NodeAttachment attachment) => attachment switch
    {
        // An approval node's own executor is plumbing: its gate is on its decision executor, which its compiler attaches (T7.4).
        NodeAttachment.Plumbing or NodeAttachment.Gate => context.UngatedNode(executor),
        _ => context.Node(executor),
    };

    /// <inheritdoc />
    public ExecutorBinding Raw(ExecutorBinding binding) => context.RawNode(binding);
}

/// <summary>The plans read from artefacts (L05, section 2): an artefact never changes, so its plan is read once in a process.</summary>
public sealed class FlowPlanCache
{
    private readonly ConcurrentDictionary<(WorkspaceId, ArtefactRef), FlowPlan> _plans = new();

    /// <summary>How many plans it keeps.</summary>
    public int Count => _plans.Count;

    /// <summary>The plan of an artefact.</summary>
    public FlowPlan Get(PublishedArtefact artefact)
    {
        ArgumentNullException.ThrowIfNull(artefact);
        return _plans.GetOrAdd((artefact.Workspace, artefact.Ref), _ => FlowPlanReader.Read(artefact.Content.Span));
    }
}
