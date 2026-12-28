using Prism.Studio.Canvas.Validation;
using Prism.Studio.Plans;

namespace Prism.Studio.Canvas.Compilation;

/// <summary>The templates a context layer compiles to, with where each part came from, for pass 7 to send to Prism-RAG and to map its findings
/// back (T10.2; L03, section 3.1).</summary>
/// <param name="Templates">The templates, in the order they are sent.</param>
/// <param name="Origins">Where their parts came from.</param>
public sealed record ContextTemplates(IReadOnlyList<TemplateDocument> Templates, IReadOnlyList<TemplateOrigin> Origins)
{
    /// <summary>No template.</summary>
    public static ContextTemplates None { get; } = new([], []);
}

/// <summary>Compiles a context layer to the templates pass 7 validates: <see cref="ContextCompiler"/> (T10.3), with its skills unpinned, since pass 7
/// runs before any resolution. <see cref="NoContextTemplates"/> compiles nothing, so that pass 7 sends nothing to Prism-RAG and maps nothing.</summary>
public interface IContextTemplateCompiler
{
    /// <summary>The templates of a context layer, with their origins.</summary>
    ContextTemplates Compile(CanvasDocument document);

    /// <summary>The templates of a context layer of a design, named after it as its publication names them.</summary>
    ContextTemplates Compile(CanvasDocument document, string design) => Compile(document);
}

/// <summary>A compiler of no template: pass 7 asks Prism-RAG nothing of the layer but its strategies.</summary>
public sealed class NoContextTemplates : IContextTemplateCompiler
{
    /// <summary>The one instance.</summary>
    public static NoContextTemplates Instance { get; } = new();

    /// <inheritdoc />
    public ContextTemplates Compile(CanvasDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return ContextTemplates.None;
    }
}

/// <summary>Pass 7 of a context layer as the modules that validate see it (T10.2, T10.3): the Publishing module implements it over the context
/// plane, and the Design module asks it at a draft's validation, so that what Prism-RAG would refuse is shown while the layer is drawn.</summary>
public interface IContextLayerCheck
{
    /// <summary>True when the deployment has a context plane.</summary>
    bool Installed { get; }

    /// <summary>Pass 7's findings for a context layer of a design at a stage: empty when the pass does not run.</summary>
    ValueTask<IReadOnlyList<Finding>> CheckAsync(Principal by, CanvasDocument document, string design, Nodes.NodeCatalogue nodes, PublicationStage stage, CancellationToken ct);
}
