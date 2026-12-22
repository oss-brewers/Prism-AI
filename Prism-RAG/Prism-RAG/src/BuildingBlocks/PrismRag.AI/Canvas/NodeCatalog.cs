using System.Collections.Frozen;
using PrismRag.Abstractions.Agents;

namespace PrismRag.AI.Canvas;

/// <summary>The node types of the pipeline catalogue (FR-ING-020), by the role each plays in a pipeline.</summary>
public static class PipelineNodeTypes
{
    /// <summary>The start of every canvas.</summary>
    public const string Begin = "begin";

    /// <summary>Reads the file into the parsed document model.</summary>
    public const string Parser = "parser";

    /// <summary>Splits by tokens.</summary>
    public const string TokenChunker = "chunker.token";

    /// <summary>Splits by titles.</summary>
    public const string TitleChunker = "chunker.title";

    /// <summary>Enriches chunks with a model.</summary>
    public const string Transformer = "transformer";

    /// <summary>Compiles knowledge artifacts.</summary>
    public const string Compiler = "compiler";

    /// <summary>Embeds and indexes the chunks.</summary>
    public const string Indexer = "indexer";

    /// <summary>The chunkers.</summary>
    public static IReadOnlySet<string> Chunkers { get; } = new HashSet<string>(StringComparer.Ordinal) { TokenChunker, TitleChunker };
}

/// <summary>
/// The node factories the plugins registered, by node type id (design document 04, section 4). A type has one factory,
/// or two: one for agent canvases and one for pipelines, such as Begin, which starts both but does different work in
/// each. A canvas finds a node's factory by the node's type and the canvas's kind.
/// </summary>
public sealed class NodeCatalog
{
    private readonly FrozenDictionary<string, IWorkflowNodeFactory[]> _factories;
    private readonly FrozenDictionary<string, IContainerNodeCompiler> _containers;
    private readonly IWorkflowNodeFactory[] _all;

    /// <summary>Creates the catalogue.</summary>
    /// <param name="factories">The node factories.</param>
    /// <param name="containers">The compilers of the container node types, each for a type a factory declares.</param>
    /// <exception cref="ArgumentException">
    /// Two factories declare the same type id other than one for agent canvases and one for pipelines, two container
    /// compilers declare the same type id, or a container compiler's type has no factory.
    /// </exception>
    public NodeCatalog(IEnumerable<IWorkflowNodeFactory> factories, IEnumerable<IContainerNodeCompiler>? containers = null)
    {
        ArgumentNullException.ThrowIfNull(factories);
        _all = [.. factories];
        foreach (var group in _all.GroupBy(factory => factory.Descriptor.TypeId, StringComparer.Ordinal).Where(group => group.Count() > 1))
        {
            var categories = group.Select(factory => factory.Descriptor.Category).ToList();
            if (categories.Count != 2 || !categories.Contains(NodeCategory.Agent) || !categories.Contains(NodeCategory.Ingestion))
            {
                throw new ArgumentException($"Two node factories declare the type '{group.Key}'.", nameof(factories));
            }
        }

        _factories = _all.GroupBy(factory => factory.Descriptor.TypeId, StringComparer.Ordinal).ToFrozenDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
        var compilers = (containers ?? []).ToList();
        if (compilers.GroupBy(compiler => compiler.TypeId, StringComparer.Ordinal).FirstOrDefault(group => group.Count() > 1) is { } twice)
        {
            throw new ArgumentException($"Two container compilers declare the type '{twice.Key}'.", nameof(containers));
        }

        if (compilers.FirstOrDefault(compiler => !_factories.ContainsKey(compiler.TypeId)) is { } orphan)
        {
            throw new ArgumentException($"The container compiler of '{orphan.TypeId}' has no node factory of that type.", nameof(containers));
        }

        _containers = compilers.ToFrozenDictionary(compiler => compiler.TypeId, StringComparer.Ordinal);
    }

    /// <summary>Every factory.</summary>
    public IEnumerable<IWorkflowNodeFactory> Factories => _all;

    /// <summary>The factory of a type, or null; of a type with one for each kind of canvas, the agent canvases'.</summary>
    public IWorkflowNodeFactory? Find(string typeId) =>
        _factories.TryGetValue(typeId, out var found) ? found.FirstOrDefault(factory => factory.Descriptor.Category != NodeCategory.Ingestion) ?? found[0] : null;

    /// <summary>The factory of a type that a canvas of the kind may use, or null.</summary>
    public IWorkflowNodeFactory? Find(string typeId, CanvasKind kind) =>
        _factories.TryGetValue(typeId, out var found) ? found.FirstOrDefault(factory => Allows(kind, factory.Descriptor.Category)) : null;

    /// <summary>The compiler of a container type, or null when the type is not a container.</summary>
    public IContainerNodeCompiler? FindContainer(string typeId) => _containers.GetValueOrDefault(typeId);

    /// <summary>The factories a canvas of the kind may use: those of its category and the shared ones.</summary>
    public IEnumerable<IWorkflowNodeFactory> For(CanvasKind kind) => _all.Where(factory => Allows(kind, factory.Descriptor.Category));

    /// <summary>True when a canvas of the kind may use a node of the category.</summary>
    public static bool Allows(CanvasKind kind, NodeCategory category) =>
        category == NodeCategory.Shared || (kind == CanvasKind.Pipeline ? category == NodeCategory.Ingestion : category == NodeCategory.Agent);
}
