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

/// <summary>Compiles a context layer to the templates pass 7 validates. The context compiler of T10.3 is the real one; until then
/// <see cref="NoContextTemplates"/> compiles nothing, so that pass 7 sends nothing to Prism-RAG and maps nothing.</summary>
public interface IContextTemplateCompiler
{
    /// <summary>The templates of a context layer, with their origins.</summary>
    ContextTemplates Compile(CanvasDocument document);
}

/// <summary>The stand-in until the context compiler (T10.3): no template.</summary>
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
