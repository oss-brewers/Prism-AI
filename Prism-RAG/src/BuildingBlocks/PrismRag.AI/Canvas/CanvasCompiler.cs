using System.Collections.Frozen;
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
/// <param name="NodeMap">The executor id of each node, by node id.</param>
public sealed record CompiledWorkflow(Workflow Workflow, string DefinitionHash, IReadOnlyDictionary<string, string> NodeMap)
{
    /// <summary>The message a run of the workflow starts with: an activation of Begin at step zero.</summary>
    public static NodeActivation Start { get; } = new(string.Empty, CanvasEdge.DefaultPort, 0);
}

/// <summary>
/// Turns a validated canvas into an Agent Framework workflow (design document 04, section 5). Compilation is pure and
/// deterministic: each node's executor has the id <c>&lt;type&gt;:&lt;nodeId&gt;</c>, nodes are bound in document
/// order, and an edge carries a <see cref="NodeActivation"/> and is taken when the activation's port is its port. A
/// node whose edges all leave from one port gets plain edges. The compiler depends on no module: what a node does
/// comes from its factory.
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

    /// <summary>Validates and compiles a canvas.</summary>
    /// <exception cref="CanvasValidationException">The canvas has errors.</exception>
    /// <exception cref="NotSupportedException">The canvas has a container node, which compiles with Phase 6.</exception>
    public CompiledWorkflow Compile(CanvasDocument document, WorkspaceId workspace, IServiceProvider services) => Compile(document, workspace, services, forRun: false);

    /// <summary>
    /// Validates and compiles a canvas for a run through a workflow host: the workflow starts with
    /// <see cref="RunInputExecutor"/>, which takes the run's input as JSON, keeps it in the workflow state and activates
    /// Begin.
    /// </summary>
    /// <exception cref="CanvasValidationException">The canvas has errors.</exception>
    /// <exception cref="NotSupportedException">The canvas has a container node, which compiles with Phase 6.</exception>
    public CompiledWorkflow CompileForRun(CanvasDocument document, WorkspaceId workspace, IServiceProvider services) => Compile(document, workspace, services, forRun: true);

    private CompiledWorkflow Compile(CanvasDocument document, WorkspaceId workspace, IServiceProvider services, bool forRun)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(services);
        var errors = _validator.Validate(document).Where(issue => issue.Severity == IssueSeverity.Error).ToList();
        if (errors.Count > 0)
        {
            throw new CanvasValidationException(errors);
        }

        if (document.Nodes.FirstOrDefault(node => node.Body is not null) is { } container)
        {
            throw new NotSupportedException($"The node '{container.Id}' holds a body; container nodes are compiled from Phase 6 on.");
        }

        var graph = new GraphValidationContext(
            document.Kind == CanvasKind.Pipeline ? NodeCategory.Ingestion : NodeCategory.Agent,
            [.. document.Nodes.Select(node => new NodeDefinition(node.Id, node.Type, node.Config) { DisplayName = node.Name })],
            [.. document.Edges.Select(edge => new GraphEdge(edge.From, edge.SourcePort, edge.To, "in"))]);

        var bindings = new Dictionary<string, ExecutorBinding>(StringComparer.Ordinal);
        foreach (var node in document.Nodes)
        {
            var executorId = ExecutorId(node);
            var binding = catalog.Find(node.Type)!.CreateExecutor(graph.FindNode(node.Id)!, new BuildContext(workspace, executorId, graph, services));
            if (binding.Id != executorId)
            {
                throw new InvalidOperationException($"The factory of '{node.Type}' made an executor with the id '{binding.Id}'; it must be '{executorId}', so that checkpoints can be traced back to the node.");
            }

            bindings[node.Id] = binding;
        }

        var begin = document.Nodes.Single(node => node.Type == PipelineNodeTypes.Begin);
        ExecutorBinding input = new RunInputExecutor();
        var builder = new WorkflowBuilder(forRun ? input : bindings[begin.Id]);
        foreach (var node in document.Nodes)
        {
            builder.BindExecutor(bindings[node.Id]);
        }

        if (forRun)
        {
            builder.AddEdge(input, bindings[begin.Id]);
        }

        foreach (var group in document.Edges.GroupBy(edge => edge.From, StringComparer.Ordinal))
        {
            var ports = group.Select(edge => edge.SourcePort).Distinct(StringComparer.Ordinal).Count();
            foreach (var edge in group)
            {
                var port = edge.SourcePort;
                if (ports == 1)
                {
                    builder.AddEdge(bindings[edge.From], bindings[edge.To]);
                }
                else
                {
                    builder.AddEdge<NodeActivation>(bindings[edge.From], bindings[edge.To], activation => activation?.Port == port);
                }
            }
        }

        var map = document.Nodes.ToFrozenDictionary(node => node.Id, ExecutorId, StringComparer.Ordinal);
        return new CompiledWorkflow(builder.Build(), CanvasSerializer.DefinitionHash(document), map);
    }

    private sealed class BuildContext(WorkspaceId workspace, string executorId, GraphValidationContext graph, IServiceProvider services) : NodeBuildContext
    {
        public override WorkspaceId Workspace => workspace;

        public override string ExecutorId => executorId;

        public override GraphValidationContext Graph => graph;

        public override IServiceProvider Services => services;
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
