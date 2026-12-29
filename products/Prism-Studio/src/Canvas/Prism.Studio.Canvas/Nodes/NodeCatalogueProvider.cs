using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.Nodes;

/// <summary>The deployment's node catalogue, assembled once from every <see cref="INodeDescriptorSource"/>: Studio's own types, the node
/// pack's, and those of extension packages (T5.3).</summary>
public interface INodeCatalogueProvider
{
    /// <summary>The catalogue.</summary>
    NodeCatalogue Catalogue { get; }

    /// <summary>The catalogue as a context layer bound to <paramref name="binding"/> draws it (T10.2): the context canvas's node types made from
    /// what that binding's Prism-RAG offers. Without a binding, or without a context plane, the catalogue itself. The provider does the I/O, not
    /// the library: the context plane's provider replaces this one where the deployment has Prism-RAG.</summary>
    /// <param name="by">Who asks: the binding is read as this person.</param>
    /// <param name="binding">The context binding a context layer names in <c>settings.binding</c>; null for none.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <exception cref="Planes.PlaneException">The binding is unknown, or its Prism-RAG cannot be reached.</exception>
    ValueTask<NodeCatalogue> CatalogueForAsync(Principal by, string? binding, CancellationToken ct) => ValueTask.FromResult(Catalogue);
}

/// <summary>Assembles the catalogue from the sources given, at first use.</summary>
/// <param name="sources">The sources, in the order they were registered.</param>
public sealed class NodeCatalogueProvider(IEnumerable<INodeDescriptorSource> sources) : INodeCatalogueProvider
{
    private readonly Lazy<NodeCatalogue> _catalogue = new(() => NodeCatalogue.From(sources));

    /// <inheritdoc />
    public NodeCatalogue Catalogue => _catalogue.Value;
}
