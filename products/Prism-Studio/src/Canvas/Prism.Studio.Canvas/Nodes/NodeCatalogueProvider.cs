using Prism.Studio.Nodes;

namespace Prism.Studio.Canvas.Nodes;

/// <summary>The deployment's node catalogue, assembled once from every <see cref="INodeDescriptorSource"/>: Studio's own types, the node
/// pack's, and those of extension packages (T5.3).</summary>
public interface INodeCatalogueProvider
{
    /// <summary>The catalogue.</summary>
    NodeCatalogue Catalogue { get; }
}

/// <summary>Assembles the catalogue from the sources given, at first use.</summary>
/// <param name="sources">The sources, in the order they were registered.</param>
public sealed class NodeCatalogueProvider(IEnumerable<INodeDescriptorSource> sources) : INodeCatalogueProvider
{
    private readonly Lazy<NodeCatalogue> _catalogue = new(() => NodeCatalogue.From(sources));

    /// <inheritdoc />
    public NodeCatalogue Catalogue => _catalogue.Value;
}
