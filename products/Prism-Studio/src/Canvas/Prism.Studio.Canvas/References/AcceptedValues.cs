using System.Text.Json;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Canvas.Validation.Rules;

namespace Prism.Studio.Canvas.References;

/// <summary>A value a node names in a field whose schema has <c>x-accepts</c> (L03, section 2.4): what the field accepts and where the value is.</summary>
/// <param name="NodeId">The node's id.</param>
/// <param name="Accepts">What the field accepts.</param>
/// <param name="Value">The value: a slug, a name, or a model target as Prism Gateway reads it.</param>
/// <param name="Pointer">The value's JSON Pointer in the document.</param>
public sealed record AcceptedValue(string NodeId, AcceptsSpec Accepts, string Value, string Pointer);

/// <summary>The values a document names, in every node, bodies included, in document order. A value that holds a reference (<c>{{…}}</c>) names
/// nothing until run time and is left out, as is an empty one. The resolver looks each up (L04, section 8).</summary>
public static class AcceptedValues
{
    /// <summary>The values of a document.</summary>
    public static IReadOnlyList<AcceptedValue> Of(CanvasDocument document, NodeCatalogue nodes)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(nodes);
        var found = new List<AcceptedValue>();
        var tree = new DocumentTree(document, nodes);
        foreach (var located in tree.All)
        {
            if (tree.DescriptorOf(located.Node) is not { } descriptor || located.Node.Config.ValueKind != JsonValueKind.Object)
            {
                continue;
            }

            foreach (var field in SchemaAnnotations.Read(descriptor.ConfigSchema))
            {
                if (field.Accepts is not { } accepts)
                {
                    continue;
                }

                foreach (var (pointer, value) in Named.Values(located.Node.Config, field.Pointer, located.Pointer + "/config"))
                {
                    var text = accepts.Kind == "model" ? ModelTargets.Of(value, accepts.Arguments.Count > 0 ? accepts.Arguments[0] : "chat")
                        : value.ValueKind == JsonValueKind.String ? value.GetString() : null;
                    if (text is { Length: > 0 } && !text.Contains("{{", StringComparison.Ordinal) && !PrismRagSkill(document.Kind, accepts, text))
                    {
                        found.Add(new AcceptedValue(located.Node.Id, accepts, text, pointer));
                    }
                }
            }
        }

        return found;
    }

    /// <summary>True for a skill a context layer names that is Prism-RAG's own (<see cref="ContextCompiler.IsPrismRagSkill"/>): no item of
    /// Studio's catalogue, so neither checked against it nor resolved (T10.3).</summary>
    internal static bool PrismRagSkill(CanvasKind kind, AcceptsSpec accepts, string value) =>
        kind == CanvasKind.Context && accepts.Kind == "catalogue" && accepts.Arguments is ["skill"] && ContextCompiler.IsPrismRagSkill(value);
}
