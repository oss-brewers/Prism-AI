using System.Collections.Frozen;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using PrismRag.Abstractions.Agents;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Canvas;

/// <summary>A canvas that does not validate and so cannot be compiled.</summary>
public sealed class CanvasValidationException : Exception
{
    /// <summary>Creates the exception.</summary>
    public CanvasValidationException()
        : this([])
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    public CanvasValidationException(string message)
        : base(message) => Issues = [];

    /// <summary>Creates the exception with a message and its cause.</summary>
    public CanvasValidationException(string message, Exception innerException)
        : base(message, innerException) => Issues = [];

    /// <summary>Creates the exception for the issues found.</summary>
    public CanvasValidationException(IReadOnlyList<ValidationIssue> issues)
        : base($"The canvas does not validate: {string.Join(" ", (issues ?? []).Select(issue => $"[{issue.Code}] {issue.Message}"))}") => Issues = issues ?? [];

    /// <summary>What the validator found.</summary>
    public IReadOnlyList<ValidationIssue> Issues { get; }
}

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
/// Compiles the nodes of one container type: Loop, Iteration or Parallel (design document 04, section 5.3). It is given
/// the container's own executor and its body, and adds the executors and edges that make the container behave.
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

    internal ContainerCompilation(CanvasNode node, WorkflowBuilder builder, ExecutorBinding executor, IServiceProvider services, Func<BodyBinding> bindBody, Func<CompiledWorkflow> compileBody)
    {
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
    public string ExecutorIdFor(string role) => $"{CanvasCompiler.ExecutorId(Node)}:{role}";

    /// <summary>Binds the body's nodes and edges into the same workflow (Loop, Parallel); the compiler connects its entry and exits.</summary>
    public BodyBinding BindBody() => _bindBody();

    /// <summary>
    /// Compiles the body as a workflow of its own (Iteration), started like a run: <see cref="RunInputExecutor"/> takes the
    /// child run's input and activates the body's entry node.
    /// </summary>
    public CompiledWorkflow CompileBody() => _compileBody();
}

/// <summary>
/// Turns a validated canvas into an Agent Framework workflow (design document 04, section 5). Compilation is pure and
/// deterministic: each node's executor has the id <c>&lt;type&gt;:&lt;nodeId&gt;</c>, nodes are bound in document
/// order, and an edge carries a <see cref="NodeActivation"/> and is taken when the activation's port is its port. A node
/// that can only finish on its default port, because all its edges leave from it, its type declares no other port and its
/// error policy does not branch, gets plain edges. A container node is compiled by the <see cref="IContainerNodeCompiler"/>
/// of its type. The compiler depends on no module: what a node does comes from its factory. Each node's executor is given
/// the run (<see cref="RunActivationContext"/>), its place in the canvas (<see cref="CanvasNodePlacement"/>) and the
/// counter of the workflow's node starts (<see cref="RunStepCounter"/>), one for each workflow compiled, through its
/// services.
/// </summary>
/// <param name="catalog">The node types there are.</param>
public sealed class CanvasCompiler(NodeCatalog catalog)
{
    private readonly CanvasValidator _validator = new(catalog);

    /// <summary>The executor id of a node.</summary>
    public static string ExecutorId(CanvasNode node)
    {
        ArgumentNullException.ThrowIfNull(node);
        return $"{node.Type}:{node.Id}";
    }

    // The issues a node run alone does not have, as the values its references read are given.
    private static readonly HashSet<string> _excusedAlone = new(StringComparer.Ordinal)
    {
        CanvasIssueCodes.BeginMissing, CanvasIssueCodes.ReferenceUnknown, CanvasIssueCodes.ReferenceNotUpstream, CanvasIssueCodes.ReferenceOutputMissing, CanvasIssueCodes.ReferenceTypeMismatch,
    };

    /// <summary>Validates and compiles a canvas.</summary>
    /// <exception cref="CanvasValidationException">The canvas has errors.</exception>
    public CompiledWorkflow Compile(CanvasDocument document, WorkspaceId workspace, IServiceProvider services) => Compile(document, workspace, services, forRun: false, run: null);

    /// <summary>
    /// Validates and compiles a canvas for a run through a workflow host: the workflow starts with
    /// <see cref="RunInputExecutor"/>, which takes the run's input as JSON, keeps it in the workflow state and activates
    /// Begin. The run, when given, is handed to every node, in memory only.
    /// </summary>
    /// <exception cref="CanvasValidationException">The canvas has errors.</exception>
    public CompiledWorkflow CompileForRun(CanvasDocument document, WorkspaceId workspace, IServiceProvider services, RunActivationContext? run = null) =>
        Compile(document, workspace, services, forRun: true, run);

    /// <summary>
    /// Validates a canvas and compiles the body of one of its containers for a child run of an item (an Iteration's,
    /// design document 04, section 5.3): <see cref="ItemInputExecutor"/> takes the child's input, seeds the variables
    /// and the item and index, and activates the body's entry; <see cref="ItemOutputExecutor"/> yields the container's
    /// <c>outputs</c> once the body has come to an end.
    /// </summary>
    /// <exception cref="CanvasValidationException">The canvas has errors.</exception>
    /// <exception cref="KeyNotFoundException">No container of the canvas has the id.</exception>
    public CompiledWorkflow CompileItemBody(CanvasDocument document, string containerId, WorkspaceId workspace, IServiceProvider services, RunActivationContext? run = null)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentException.ThrowIfNullOrWhiteSpace(containerId);
        ArgumentNullException.ThrowIfNull(services);
        var errors = _validator.Validate(document).Where(issue => issue.Severity == IssueSeverity.Error).ToList();
        if (errors.Count > 0)
        {
            throw new CanvasValidationException(errors);
        }

        return new Compilation(catalog, document, workspace, services, run).CompileItem(containerId);
    }

    private CompiledWorkflow Compile(CanvasDocument document, WorkspaceId workspace, IServiceProvider services, bool forRun, RunActivationContext? run)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(services);
        // A node run alone (FR-AGT-042) starts at debug.seed, which writes the values the node reads: its canvas has no
        // Begin, and its references may name the nodes and variables of the canvas it was taken from.
        var alone = document.Nodes.Count > 0 && document.Nodes[0].Type == DebugSeedNodeFactory.TypeId;
        var errors = _validator.Validate(document).Where(issue => issue.Severity == IssueSeverity.Error && !(alone && _excusedAlone.Contains(issue.Code))).ToList();
        if (errors.Count > 0)
        {
            throw new CanvasValidationException(errors);
        }

        var compilation = new Compilation(catalog, document, workspace, services, run);
        var root = new Placement(null, null);
        var bindings = compilation.CreateBindings(document.Graph, root);
        var begin = alone ? document.Nodes[0] : document.Nodes.Single(node => node.Type == PipelineNodeTypes.Begin);
        ExecutorBinding input = new RunInputExecutor();
        var builder = new WorkflowBuilder(forRun ? input : bindings[begin.Id]);
        compilation.Wire(builder, document.Graph, bindings, root, entries =>
        {
            // The run's input enters Begin before any edge of the canvas, as it always has, so that the graph reads the same.
            if (forRun)
            {
                builder.AddEdge(input, entries[begin.Id]);
            }
        });

        return new CompiledWorkflow(Runs.RunMetrics.Instrument(builder).Build(), CanvasSerializer.DefinitionHash(document), compilation.NodeMap.ToFrozenDictionary(StringComparer.Ordinal));
    }

    // Where the nodes of a graph stand: the innermost loop and iteration whose bodies hold them, and the counter of the
    // node starts of the workflow they are part of, one for each workflow compiled (a body compiled on its own has its own).
    private sealed record Placement(string? Loop, string? Item)
    {
        public RunStepCounter Steps { get; init; } = new();
    }

    private sealed record WiredGraph(IReadOnlyDictionary<string, ExecutorBinding> Entries, IReadOnlyDictionary<string, ExecutorBinding> Exits);

    private sealed class Compilation(NodeCatalog catalog, CanvasDocument document, WorkspaceId workspace, IServiceProvider services, RunActivationContext? run)
    {
        public Dictionary<string, string> NodeMap { get; } = new(StringComparer.Ordinal);

        // The executors the factories make for the nodes of one graph.
        public Dictionary<string, ExecutorBinding> CreateBindings(CanvasGraph graph, Placement placement)
        {
            var context = Context(graph);
            var bindings = new Dictionary<string, ExecutorBinding>(StringComparer.Ordinal);
            foreach (var node in graph.Nodes)
            {
                var executorId = ExecutorId(node);
                var nodeServices = new NodeServices(services, run, new CanvasNodePlacement(document, node.Id, placement.Loop, placement.Item), new NodeRequestPorts(RequestKinds(catalog.Find(node.Type, document.Kind)!.Descriptor)), placement.Steps);
                var binding = catalog.Find(node.Type, document.Kind)!.CreateExecutor(context.FindNode(node.Id)!, new BuildContext(workspace, executorId, context, nodeServices));
                if (binding.Id != executorId)
                {
                    throw new InvalidOperationException($"The factory of '{node.Type}' made an executor with the id '{binding.Id}'; it must be '{executorId}', so that checkpoints can be traced back to the node.");
                }

                bindings[node.Id] = binding;
                NodeMap[node.Id] = executorId;
            }

            return bindings;
        }

        // Binds the executors of a graph, compiles its containers and adds its edges.
        public WiredGraph Wire(WorkflowBuilder builder, CanvasGraph graph, Dictionary<string, ExecutorBinding> bindings, Placement placement, Action<IReadOnlyDictionary<string, ExecutorBinding>>? beforeEdges = null)
        {
            foreach (var node in graph.Nodes)
            {
                builder.BindExecutor(bindings[node.Id]);

                // A request port of each kind the node may ask with: the node sends its question there, addressed to
                // it, and the port hands the reply back (design document 04, section 6.2).
                foreach (var kind in RequestKinds(catalog.Find(node.Type, document.Kind)!.Descriptor).Order(StringComparer.Ordinal))
                {
                    var port = RequestPort.Create<JsonElement, JsonElement>(NodeRequestKinds.PortId(kind, node.Id)).BindAsExecutor();
                    builder.AddEdge<JsonElement>(bindings[node.Id], port, question => question.ValueKind == JsonValueKind.Object);
                    builder.AddEdge<JsonElement>(port, bindings[node.Id], reply => reply.ValueKind != JsonValueKind.Undefined);
                }
            }

            var entries = new Dictionary<string, ExecutorBinding>(bindings, StringComparer.Ordinal);
            var exits = new Dictionary<string, ExecutorBinding>(bindings, StringComparer.Ordinal);
            foreach (var node in graph.Nodes.Where(node => node.Body is not null))
            {
                var factory = catalog.Find(node.Type, document.Kind)!;
                var inner = factory.Descriptor.BodyScope switch
                {
                    VariableScopes.Loop => placement with { Loop = node.Id },
                    VariableScopes.Item => placement with { Item = node.Id },
                    _ => placement,
                };
                var containerServices = new NodeServices(services, run, new CanvasNodePlacement(document, node.Id, placement.Loop, placement.Item), new NodeRequestPorts(RequestKinds(factory.Descriptor)), placement.Steps);
                var container = catalog.FindContainer(node.Type)!.Compile(new ContainerCompilation(
                    node,
                    builder,
                    bindings[node.Id],
                    containerServices,
                    () => BindBody(builder, node.Body!, inner),
                    () => CompileBody(node, inner with { Steps = new RunStepCounter() })));
                entries[node.Id] = container.Entry;
                exits[node.Id] = container.Exit;
            }

            beforeEdges?.Invoke(entries);
            foreach (var group in graph.Edges.GroupBy(edge => edge.From, StringComparer.Ordinal))
            {
                var source = graph.Nodes.First(node => node.Id == group.Key);
                var plain = group.All(edge => edge.SourcePort == CanvasEdge.DefaultPort)
                    && catalog.Find(source.Type, document.Kind)!.Descriptor is { Outputs.Count: 0, ConfiguredOutputs: null }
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

        private BodyBinding BindBody(WorkflowBuilder builder, CanvasGraph body, Placement placement)
        {
            var bindings = CreateBindings(body, placement);
            var wired = Wire(builder, body, bindings, placement);
            var entries = CanvasValidator.Entries(body);
            var lastIds = body.Nodes.Where(node => body.Edges.All(edge => edge.From != node.Id)).Select(node => node.Id).ToList();
            return new BodyBinding(wired.Entries[entries[0]], [.. lastIds.Select(id => wired.Exits[id])], wired.Entries)
            {
                Entries = [.. entries.Select(id => wired.Entries[id])],
                ExitNodeIds = lastIds,
            };
        }

        private CompiledWorkflow CompileBody(CanvasNode container, Placement placement)
        {
            var body = container.Body!;
            var bindings = CreateBindings(body, placement);
            ExecutorBinding input = new RunInputExecutor();
            var builder = new WorkflowBuilder(input);
            Wire(builder, body, bindings, placement, entries => builder.AddEdge(input, entries[CanvasValidator.Entries(body).Single()]));
            var map = body.Nodes.ToFrozenDictionary(node => node.Id, ExecutorId, StringComparer.Ordinal);
            return new CompiledWorkflow(Runs.RunMetrics.Instrument(builder).Build(), $"{CanvasSerializer.DefinitionHash(document)}:{container.Id}", map);
        }

        // The body of a container compiled for an item's child run, with the item's input and the container's outputs.
        public CompiledWorkflow CompileItem(string containerId)
        {
            var (container, outer) = Locate(document.Graph, containerId, new Placement(null, null))
                ?? throw new KeyNotFoundException($"The canvas has no container '{containerId}'.");
            var inner = outer with { Item = container.Id };
            var body = container.Body!;
            var bindings = CreateBindings(body, inner);
            ExecutorBinding input = new ItemInputExecutor(container.Id, services.GetService(typeof(PrismRag.Abstractions.Storage.IBlobStore)) as PrismRag.Abstractions.Storage.IBlobStore, run);
            var builder = new WorkflowBuilder(input);
            var wired = Wire(builder, body, bindings, inner, entries => builder.AddEdge(input, entries[CanvasValidator.Entries(body)[0]]));
            var placement = new CanvasNodePlacement(document, container.Id, inner.Loop, inner.Item);
            ExecutorBinding output = new ItemOutputExecutor(container, new NodeServices(services, run, placement, new NodeRequestPorts(new HashSet<string>(StringComparer.Ordinal)), inner.Steps));
            builder.BindExecutor(output);
            foreach (var last in body.Nodes.Where(node => body.Edges.All(edge => edge.From != node.Id)))
            {
                builder.AddEdge<NodeActivation>(wired.Exits[last.Id], output, CanvasEdge.Ends);
            }

            builder.WithOutputFrom(output);
            var map = body.Nodes.ToFrozenDictionary(node => node.Id, ExecutorId, StringComparer.Ordinal);
            return new CompiledWorkflow(Runs.RunMetrics.Instrument(builder).Build(), ItemBodies.VersionOf(CanvasSerializer.DefinitionHash(document), container.Id), map);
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

                var inner = catalog.Find(node.Type, document.Kind)?.Descriptor.BodyScope switch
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

        private GraphValidationContext Context(CanvasGraph graph) => new(
            document.Kind == CanvasKind.Pipeline ? NodeCategory.Ingestion : NodeCategory.Agent,
            [.. graph.Nodes.Select(node => new NodeDefinition(node.Id, node.Type, node.Config) { DisplayName = node.Name })],
            [.. graph.Edges.Select(edge => new GraphEdge(edge.From, edge.SourcePort, edge.To, "in"))]);
    }

    private sealed class BuildContext(WorkspaceId workspace, string executorId, GraphValidationContext graph, IServiceProvider services) : NodeBuildContext
    {
        public override WorkspaceId Workspace => workspace;

        public override string ExecutorId => executorId;

        public override GraphValidationContext Graph => graph;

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

    // The services a node's executor sees: the container's, with the run, the node's place, its request ports and the
    // counter of the workflow's node starts, which are the compiler's.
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

/// <summary>Compiled workflows by definition hash, the least recently used dropped first when it is full.</summary>
/// <param name="capacity">How many it holds.</param>
public sealed class CompiledWorkflowCache(int capacity = CompiledWorkflowCache.DefaultCapacity)
{
    /// <summary>How many compiled workflows the cache holds unless told otherwise.</summary>
    public const int DefaultCapacity = 256;

    private readonly Lock _gate = new();
    private readonly LinkedList<(string Hash, CompiledWorkflow Workflow)> _order = [];
    private readonly Dictionary<string, LinkedListNode<(string Hash, CompiledWorkflow Workflow)>> _byHash = new(StringComparer.Ordinal);
    private readonly int _capacity = capacity > 0 ? capacity : throw new ArgumentOutOfRangeException(nameof(capacity), capacity, "The cache must hold at least one workflow.");

    /// <summary>How many it holds now.</summary>
    public int Count
    {
        get
        {
            lock (_gate)
            {
                return _byHash.Count;
            }
        }
    }

    /// <summary>The workflow of a definition hash, compiled now when the cache does not hold it.</summary>
    public CompiledWorkflow GetOrAdd(string definitionHash, Func<CompiledWorkflow> compile)
    {
        ArgumentException.ThrowIfNullOrEmpty(definitionHash);
        ArgumentNullException.ThrowIfNull(compile);
        lock (_gate)
        {
            if (_byHash.TryGetValue(definitionHash, out var found))
            {
                _order.Remove(found);
                _order.AddFirst(found);
                return found.Value.Workflow;
            }
        }

        var compiled = compile();
        lock (_gate)
        {
            if (_byHash.TryGetValue(definitionHash, out var raced))
            {
                return raced.Value.Workflow;
            }

            _byHash[definitionHash] = _order.AddFirst((definitionHash, compiled));
            if (_byHash.Count > _capacity)
            {
                var oldest = _order.Last!;
                _order.RemoveLast();
                _byHash.Remove(oldest.Value.Hash);
            }

            return compiled;
        }
    }
}
