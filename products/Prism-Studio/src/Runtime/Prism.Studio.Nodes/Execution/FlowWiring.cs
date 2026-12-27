using System.Collections.Frozen;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.References;
using Prism.Studio.Nodes;
using Prism.Studio.Plans;

namespace Prism.Studio.Nodes.Execution;

/// <summary>A canvas compiled into a framework workflow.</summary>
/// <param name="Workflow">The workflow.</param>
/// <param name="DefinitionHash">The definition hash of the canvas it was compiled from.</param>
/// <param name="NodeMap">The executor id of each node, by node id, the nodes of container bodies among them.</param>
public sealed record CompiledWorkflow(Workflow Workflow, string DefinitionHash, IReadOnlyDictionary<string, string> NodeMap)
{
    /// <summary>The message a run of the workflow starts with: an activation of Begin at step zero.</summary>
    public static NodeActivation Start { get; } = new(string.Empty, CanvasEdge.DefaultPort, 0);
}

/// <summary>Where the edges of a container meet it: the executor its incoming edges enter, and the one its outgoing edges leave.</summary>
/// <param name="Entry">The executor the container's incoming edges enter.</param>
/// <param name="Exit">The executor the container's outgoing edges leave; it sends <see cref="NodeActivation"/>s from the container's node id.</param>
public sealed record ContainerBinding(ExecutorBinding Entry, ExecutorBinding Exit);

/// <summary>The nodes of a container's body bound into the graph.</summary>
/// <param name="Entry">The executor of the body's entry node.</param>
/// <param name="Exits">The executors of the body's last nodes, those no edge of the body leaves.</param>
/// <param name="Nodes">The executor of each body node, by node id.</param>
public sealed record BodyBinding(ExecutorBinding Entry, IReadOnlyList<ExecutorBinding> Exits, IReadOnlyDictionary<string, ExecutorBinding> Nodes)
{
    /// <summary>The executors of every entry: the one of <see cref="Entry"/>, or one per branch of a Parallel's body.</summary>
    public IReadOnlyList<ExecutorBinding> Entries { get; init; } = [Entry];

    /// <summary>The node ids of the body's last nodes, in the order of <see cref="Exits"/>.</summary>
    public IReadOnlyList<string> ExitNodeIds { get; init; } = [];
}

/// <summary>
/// Compiles the nodes of one container type: Loop, Iteration or Parallel (design document 04, section 5.3), or of a composite type without a
/// body, such as agent (T7.3). It is given the node's own executor and its body, and adds the executors and edges that make the node behave.
/// </summary>
public interface IContainerNodeCompiler
{
    /// <summary>The node type it compiles.</summary>
    string TypeId { get; }

    /// <summary>Compiles one container node into the workflow being built.</summary>
    ContainerBinding Compile(ContainerCompilation compilation);

    /// <summary>
    /// Whether the body is branches that start together (Parallel): each node no edge of the body enters is a branch's
    /// entry. Any other body has exactly one entry.
    /// </summary>
    bool HasBranches => false;

    /// <summary>
    /// The settings of the container that are read inside its body, after its body's nodes have run, such as a Loop's
    /// <c>until</c> or an Iteration's <c>outputs</c>: their references are checked as the body's, and the container's own
    /// executor does not resolve them.
    /// </summary>
    IReadOnlyCollection<string> BodySettings => [];
}

/// <summary>What a container compiler is given: the node, the builder, the node's own executor, and its body to bind.</summary>
public sealed class ContainerCompilation
{
    private readonly Func<BodyBinding> _bindBody;
    private readonly Func<CompiledWorkflow> _compileBody;

    internal ContainerCompilation(CanvasNode node, WorkflowBuilder builder, ExecutorBinding executor, IServiceProvider services, Func<BodyBinding> bindBody, Func<CompiledWorkflow> compileBody,
        IExecutorAttacher? attacher = null)
    {
        Attacher = attacher ?? PlainAttacher.Instance;
        Node = node;
        Builder = builder;
        Executor = executor;
        Services = services;
        _bindBody = bindBody;
        _compileBody = compileBody;
    }

    /// <summary>The container node.</summary>
    public CanvasNode Node { get; }

    /// <summary>The builder of the workflow the container is part of.</summary>
    public WorkflowBuilder Builder { get; }

    /// <summary>The executor the node's factory made, already bound, with the id <c>&lt;type&gt;:&lt;nodeId&gt;</c>.</summary>
    public ExecutorBinding Executor { get; }

    /// <summary>The services the node's executors see.</summary>
    public IServiceProvider Services { get; }

    /// <summary>The id an executor the compiler adds for the container should have, from a role such as <c>exit</c>.</summary>
    public string ExecutorIdFor(string role) => $"{FlowWiring.ExecutorId(Node)}:{role}";

    /// <summary>How the wiring joins executors to the host: Prism AI Workflow's build context in a runtime host, which a composite node such as
    /// an agent reaches through it, or nothing at all.</summary>
    public IExecutorAttacher Attacher { get; } = PlainAttacher.Instance;

    /// <summary>Attaches an executor the compiler adds for the container, such as a loop's tail: plumbing, which no tenant may gate.</summary>
    public ExecutorBinding Attach(Executor executor) => Attacher.Attach(executor, NodeAttachment.Plumbing);

    /// <summary>Binds the body's nodes and edges into the same workflow (Loop, Parallel); the compiler connects its entry and exits.</summary>
    public BodyBinding BindBody() => _bindBody();

    /// <summary>
    /// Compiles the body as a workflow of its own (Iteration), started like a run: <see cref="RunInputExecutor"/> takes the
    /// child run's input and activates the body's entry node.
    /// </summary>
    public CompiledWorkflow CompileBody() => _compileBody();
}

/// <summary>The node types a host runs: the factory and, for a container, the compiler of each type, with its built-in descriptor (L01,
/// section 3). A type without a factory is not available in this host.</summary>
public sealed class NodeFactories
{
    private readonly FrozenDictionary<string, IWorkflowNodeFactory> _factories;
    private readonly FrozenDictionary<string, IContainerNodeCompiler> _containers;
    private readonly NodeCatalogue _catalogue;

    /// <summary>Registers the types.</summary>
    /// <exception cref="ArgumentException">A type is registered twice, or a container compiler's type has no factory.</exception>
    public NodeFactories(IEnumerable<IWorkflowNodeFactory> factories, IEnumerable<IContainerNodeCompiler> containers, NodeCatalogue catalogue)
    {
        ArgumentNullException.ThrowIfNull(factories);
        ArgumentNullException.ThrowIfNull(containers);
        _catalogue = catalogue ?? throw new ArgumentNullException(nameof(catalogue));
        _factories = Unique(factories, f => f.TypeId, "node type");
        _containers = Unique(containers, c => c.TypeId, "container compiler");
        if (_containers.Keys.FirstOrDefault(type => !_factories.ContainsKey(type)) is { } orphan)
        {
            throw new ArgumentException($"The container compiler of '{orphan}' has no factory of its type.", nameof(containers));
        }
    }

    /// <summary>The factory of a type; null when the host does not run it.</summary>
    public IWorkflowNodeFactory? Find(string typeId) => _factories.GetValueOrDefault(typeId);

    /// <summary>The compiler of a container type.</summary>
    public IContainerNodeCompiler? FindContainer(string typeId) => _containers.GetValueOrDefault(typeId);

    /// <summary>The descriptor of a flow's node type.</summary>
    public NodeDescriptor Descriptor(string typeId) =>
        (_factories.GetValueOrDefault(typeId) as IDescribedNodeFactory)?.Descriptor ?? _catalogue.Find(typeId, CanvasKind.Flow)
        ?? throw new InvalidOperationException($"The node type '{typeId}' has no descriptor.");

    /// <summary>The types the host runs.</summary>
    public IReadOnlyCollection<string> Types => _factories.Keys;

    private static FrozenDictionary<string, T> Unique<T>(IEnumerable<T> items, Func<T, string> type, string what)
    {
        var byType = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var item in items)
        {
            if (!byType.TryAdd(type(item), item))
            {
                throw new ArgumentException($"The {what} '{type(item)}' is registered twice.", nameof(items));
            }
        }

        return byType.ToFrozenDictionary(StringComparer.Ordinal);
    }
}

/// <summary>The activations a body's last nodes send.</summary>
public static class Activations
{
    /// <summary>Whether an activation ends the node it comes from: it is on a port other than a container's own.</summary>
    public static bool Ends(NodeActivation? activation) => activation is not null && !CanvasEdge.IsContainerPort(activation.Port);
}

/// <summary>Turns a flow's graph into an Agent Framework workflow (L05, section 4.1): the back half of the moved compiler, from the point where the
/// graph is valid, which a published plan is. Wiring is pure and deterministic: each node's executor has the id <c>&lt;type&gt;:&lt;nodeId&gt;</c>,
/// nodes are bound in document order, and an edge carries a <see cref="NodeActivation"/> and is taken when the activation's port is its port. A node
/// that can only finish on its default port gets plain edges. A container node is wired by the <see cref="IContainerNodeCompiler"/> of its type.
/// Each node's executor is given the run (<see cref="RunActivationContext"/>), its place (<see cref="CanvasNodePlacement"/>) and the counter of the
/// workflow's node starts (<see cref="RunStepCounter"/>), through its services. A node whose type the host does not run fails the build.</summary>
/// <param name="factories">The node types the host runs.</param>
public sealed class FlowWiring(NodeFactories factories)
{
    /// <summary>The executor id of a node.</summary>
    public static string ExecutorId(CanvasNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return $"{node.Type}:{node.Id}";
    }

    /// <summary>The nodes of a graph no edge of it enters, in document order: its entries.</summary>
    public static IReadOnlyList<string> Entries(CanvasGraph graph)
    {
        ArgumentNullException.ThrowIfNull(graph);
        return [.. graph.Nodes.Where(node => graph.Edges.All(edge => edge.To != node.Id)).Select(node => node.Id)];
    }

    /// <summary>Wires a flow. For a run through a workflow host, the workflow starts with <see cref="RunInputExecutor"/>, which takes the run's
    /// input as JSON, keeps it in the workflow state and activates Begin; otherwise it starts at Begin.</summary>
    /// <exception cref="InvalidOperationException">A node's type is not run by this host.</exception>
    public CompiledWorkflow Wire(CanvasDocument document, string definitionHash, WorkspaceId workspace, IServiceProvider services, RunActivationContext? run = null,
        bool forRun = true, IExecutorAttacher? attacher = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(services);
        var attach = attacher ?? PlainAttacher.Instance;
        var compilation = new Compilation(factories, document, workspace, services, run, attach);
        var root = new Placement(null, null);
        var bindings = compilation.CreateBindings(document.Graph, root);
        var begin = document.Nodes.First(node => node.Type == "begin");
        var input = attach.Attach(new RunInputExecutor(), NodeAttachment.Plumbing);
        var builder = new WorkflowBuilder(forRun ? input : bindings[begin.Id]);
        var wired = compilation.Wire(builder, document.Graph, bindings, root, definitionHash, entries =>
        {
            // The run's input enters Begin before any edge of the flow, so that the graph reads the same.
            if (forRun)
            {
                builder.AddEdge(input, entries[begin.Id]);
            }
        });

        // A run's result: each node no edge leaves yields the flow's result when it comes to an end.
        if (forRun)
        {
            var result = attach.Attach(new FlowResultExecutor(services.GetService(typeof(IRunBlobStore)) as IRunBlobStore, run), NodeAttachment.Plumbing);
            builder.BindExecutor(result);
            foreach (var last in document.Graph.Nodes.Where(node => document.Graph.Edges.All(edge => edge.From != node.Id)))
            {
                builder.AddEdge<NodeActivation>(wired.Exits[last.Id], result, Activations.Ends);
            }

            builder.WithOutputFrom(result);
        }

        return new CompiledWorkflow(builder.Build(), definitionHash, compilation.NodeMap.ToFrozenDictionary(StringComparer.Ordinal));
    }

    /// <summary>Wires the body of one of a flow's containers for a child run of an item (an Iteration's): <see cref="ItemInputExecutor"/> takes the
    /// child's input, seeds the variables, the item and its index, and activates the body's entry; <see cref="ItemOutputExecutor"/> yields the
    /// container's outputs once the body has come to an end.</summary>
    /// <exception cref="KeyNotFoundException">No container of the flow has the id.</exception>
    public CompiledWorkflow WireItemBody(CanvasDocument document, string definitionHash, string containerId, WorkspaceId workspace, IServiceProvider services,
        RunActivationContext? run = null, IExecutorAttacher? attacher = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(containerId);
        ArgumentNullException.ThrowIfNull(services);
        return new Compilation(factories, document, workspace, services, run, attacher ?? PlainAttacher.Instance).CompileItem(containerId, definitionHash);
    }

    /// <summary>Wires a published flow plan for an instance (L05, section 4.1): its graph and variables as a document; the version names the
    /// workflow, and a version <c>&lt;version&gt;:&lt;container&gt;</c> is an item's body of that container.</summary>
    public CompiledWorkflow Wire(FlowPlan plan, string version, WorkspaceId workspace, IServiceProvider services, RunActivationContext? run, IExecutorAttacher? attacher = null)
    {
        ArgumentNullException.ThrowIfNull(plan);
        var document = FlowPlanDocuments.ToDocument(plan);
        var (_, container) = ItemBodies.Parse(version);
        return container is null
            ? Wire(document, version, workspace, services, run, forRun: true, attacher)
            : WireItemBody(document, version, container, workspace, services, run, attacher);
    }

    // Where the nodes of a graph stand: the innermost loop and iteration whose bodies hold them, and the counter of the
    // node starts of the workflow they are part of, one for each workflow wired (a body wired on its own has its own).
    private sealed record Placement(string? Loop, string? Item)
    {
        public RunStepCounter Steps { get; init; } = new();
    }

    private sealed record WiredGraph(IReadOnlyDictionary<string, ExecutorBinding> Entries, IReadOnlyDictionary<string, ExecutorBinding> Exits);

    private sealed class Compilation(NodeFactories factories, CanvasDocument document, WorkspaceId workspace, IServiceProvider services, RunActivationContext? run,
        IExecutorAttacher attacher)
    {
        public Dictionary<string, string> NodeMap { get; } = new(StringComparer.Ordinal);

        // The executors the factories make for the nodes of one graph.
        public Dictionary<string, ExecutorBinding> CreateBindings(CanvasGraph graph, Placement placement)
        {
            var bindings = new Dictionary<string, ExecutorBinding>(StringComparer.Ordinal);
            foreach (var node in graph.Nodes)
            {
                var factory = factories.Find(node.Type)
                    ?? throw new InvalidOperationException($"The node type '{node.Type}' is not available in this host.");
                var executorId = ExecutorId(node);
                var nodeServices = new NodeServices(services, run, new CanvasNodePlacement(document, node.Id, placement.Loop, placement.Item),
                    new NodeRequestPorts(RequestKinds(factories.Descriptor(node.Type))), placement.Steps);
                var executor = factory.CreateExecutor(new NodeDefinition(node.Id, node.Type, node.Config) { DisplayName = node.Name }, new BuildContext(workspace, executorId, nodeServices));
                var binding = attacher.Attach(executor, NodeAttachments.Of(node.Type));
                if (binding.Id != executorId)
                {
                    throw new InvalidOperationException($"The factory of '{node.Type}' made an executor with the id '{binding.Id}'; it must be '{executorId}', so that checkpoints can be traced back to the node.");
                }

                bindings[node.Id] = binding;
                NodeMap[node.Id] = executorId;
            }

            return bindings;
        }

        // Binds the executors of a graph, wires its containers and adds its edges.
        public WiredGraph Wire(WorkflowBuilder builder, CanvasGraph graph, Dictionary<string, ExecutorBinding> bindings, Placement placement, string definitionHash,
            Action<IReadOnlyDictionary<string, ExecutorBinding>>? beforeEdges = null)
        {
            foreach (var node in graph.Nodes)
            {
                builder.BindExecutor(bindings[node.Id]);

                // A request port of each kind the node may ask with: the node sends its question there, addressed to it, and the port hands
                // the reply back. A gate of the host asks through the host, not a port of its own.
                IEnumerable<string> kinds = NodeAttachments.Of(node.Type) == NodeAttachment.Gate ? [] : RequestKinds(factories.Descriptor(node.Type));
                foreach (var kind in kinds.Order(StringComparer.Ordinal))
                {
                    var port = attacher.Raw(RequestPort.Create<JsonElement, JsonElement>(NodeRequestKinds.PortId(kind, node.Id)).BindAsExecutor());
                    builder.AddEdge<JsonElement>(bindings[node.Id], port, question => question.ValueKind == JsonValueKind.Object);
                    builder.AddEdge<JsonElement>(port, bindings[node.Id], reply => reply.ValueKind != JsonValueKind.Undefined);
                }
            }

            var entries = new Dictionary<string, ExecutorBinding>(bindings, StringComparer.Ordinal);
            var exits = new Dictionary<string, ExecutorBinding>(bindings, StringComparer.Ordinal);
            // A node with a body, and a composite node without one whose type has a compiler (agent: Prism-Agents' node beside its own).
            foreach (var node in graph.Nodes.Where(node => node.Body is not null || factories.FindContainer(node.Type) is not null))
            {
                var descriptor = factories.Descriptor(node.Type);
                var inner = descriptor.BodyScope switch
                {
                    VariableScopes.Loop => placement with { Loop = node.Id },
                    VariableScopes.Item => placement with { Item = node.Id },
                    _ => placement,
                };
                var containerServices = new NodeServices(services, run, new CanvasNodePlacement(document, node.Id, placement.Loop, placement.Item),
                    new NodeRequestPorts(RequestKinds(descriptor)), placement.Steps);
                var compiler = factories.FindContainer(node.Type) ?? throw new InvalidOperationException($"The container '{node.Type}' has no compiler in this host.");
                var container = compiler.Compile(new ContainerCompilation(
                    node,
                    builder,
                    bindings[node.Id],
                    containerServices,
                    () => BindBody(builder, node.Body!, inner, definitionHash),
                    () => CompileBody(node, inner with { Steps = new RunStepCounter() }, definitionHash),
                    attacher));
                entries[node.Id] = container.Entry;
                exits[node.Id] = container.Exit;
            }

            beforeEdges?.Invoke(entries);
            foreach (var group in graph.Edges.GroupBy(edge => edge.From, StringComparer.Ordinal))
            {
                var source = graph.Nodes.First(node => node.Id == group.Key);
                var plain = group.All(edge => edge.SourcePort == CanvasEdge.DefaultPort)
                    && factories.Descriptor(source.Type) is { Outputs.Count: 0, ConfiguredOutputs: null }
                    && ErrorPolicy.FromConfig(source.Config).Action != ErrorAction.Branch;
                foreach (var edge in group)
                {
                    var port = edge.SourcePort;
                    if (plain)
                    {
                        builder.AddEdge(exits[edge.From], entries[edge.To]);
                    }
                    else
                    {
                        builder.AddEdge<NodeActivation>(exits[edge.From], entries[edge.To], activation => activation?.Port == port);
                    }
                }
            }

            return new WiredGraph(entries, exits);
        }

        private BodyBinding BindBody(WorkflowBuilder builder, CanvasGraph body, Placement placement, string definitionHash)
        {
            var bindings = CreateBindings(body, placement);
            var wired = Wire(builder, body, bindings, placement, definitionHash);
            var entries = Entries(body);
            var lastIds = body.Nodes.Where(node => body.Edges.All(edge => edge.From != node.Id)).Select(node => node.Id).ToList();
            return new BodyBinding(wired.Entries[entries[0]], [.. lastIds.Select(id => wired.Exits[id])], wired.Entries)
            {
                Entries = [.. entries.Select(id => wired.Entries[id])],
                ExitNodeIds = lastIds,
            };
        }

        private CompiledWorkflow CompileBody(CanvasNode container, Placement placement, string definitionHash)
        {
            var body = container.Body!;
            var bindings = CreateBindings(body, placement);
            var input = attacher.Attach(new RunInputExecutor(), NodeAttachment.Plumbing);
            var builder = new WorkflowBuilder(input);
            Wire(builder, body, bindings, placement, definitionHash, entries => builder.AddEdge(input, entries[Entries(body)[0]]));
            var map = body.Nodes.ToFrozenDictionary(node => node.Id, ExecutorId, StringComparer.Ordinal);
            return new CompiledWorkflow(builder.Build(), $"{definitionHash}:{container.Id}", map);
        }

        // The body of a container wired for an item's child run, with the item's input and the container's outputs.
        public CompiledWorkflow CompileItem(string containerId, string definitionHash)
        {
            var (container, outer) = Locate(document.Graph, containerId, new Placement(null, null))
                ?? throw new KeyNotFoundException($"The flow has no container '{containerId}'.");
            var inner = outer with { Item = container.Id };
            var body = container.Body!;
            var bindings = CreateBindings(body, inner);
            var input = attacher.Attach(new ItemInputExecutor(container.Id, services.GetService(typeof(IRunBlobStore)) as IRunBlobStore, run), NodeAttachment.Plumbing);
            var builder = new WorkflowBuilder(input);
            var wired = Wire(builder, body, bindings, inner, definitionHash, entries => builder.AddEdge(input, entries[Entries(body)[0]]));
            var placement = new CanvasNodePlacement(document, container.Id, inner.Loop, inner.Item);
            var output = attacher.Attach(new ItemOutputExecutor(container, new NodeServices(services, run, placement, new NodeRequestPorts(new HashSet<string>(StringComparer.Ordinal)), inner.Steps)), NodeAttachment.Plumbing);
            builder.BindExecutor(output);
            foreach (var last in body.Nodes.Where(node => body.Edges.All(edge => edge.From != node.Id)))
            {
                builder.AddEdge<NodeActivation>(wired.Exits[last.Id], output, Activations.Ends);
            }

            builder.WithOutputFrom(output);
            var map = body.Nodes.ToFrozenDictionary(node => node.Id, ExecutorId, StringComparer.Ordinal);
            return new CompiledWorkflow(builder.Build(), ItemBodies.VersionOf(definitionHash, container.Id), map);
        }

        // A container anywhere in a graph, with the placement of the graph that holds it.
        private (CanvasNode Container, Placement Placement)? Locate(CanvasGraph graph, string id, Placement placement)
        {
            foreach (var node in graph.Nodes.Where(node => node.Body is not null))
            {
                if (node.Id == id)
                {
                    return (node, placement);
                }

                var inner = factories.Descriptor(node.Type).BodyScope switch
                {
                    VariableScopes.Loop => placement with { Loop = node.Id },
                    VariableScopes.Item => placement with { Item = node.Id },
                    _ => placement,
                };
                if (Locate(node.Body!, id, inner) is { } found)
                {
                    return found;
                }
            }

            return null;
        }
    }

    private sealed class BuildContext(WorkspaceId workspace, string executorId, IServiceProvider services) : NodeBuildContext
    {
        public override WorkspaceId Workspace => workspace;

        public override string ExecutorId => executorId;

        public override IServiceProvider Services => services;
    }

    /// <summary>The kinds of request port a node of the type gets: those it declares, and approval when its effect must not be repeated.</summary>
    public static IReadOnlySet<string> RequestKinds(NodeDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        var kinds = new HashSet<string>(descriptor.RequestPorts, StringComparer.Ordinal);
        if (!descriptor.Repeatable)
        {
            kinds.Add(NodeRequestKinds.Approval);
        }

        return kinds;
    }

    // The services a node's executor sees: the host's, with the run, the node's place, its request ports and the counter of the workflow's node
    // starts, which are the wiring's.
    private sealed class NodeServices(IServiceProvider inner, RunActivationContext? run, CanvasNodePlacement placement, NodeRequestPorts ports, RunStepCounter steps) : IServiceProvider
    {
        public object? GetService(Type serviceType)
        {
            if (serviceType == typeof(RunActivationContext))
            {
                return run;
            }

            if (serviceType == typeof(NodeRequestPorts))
            {
                return ports;
            }

            if (serviceType == typeof(RunStepCounter))
            {
                return steps;
            }

            return serviceType == typeof(CanvasNodePlacement) ? placement : inner.GetService(serviceType);
        }
    }
}
