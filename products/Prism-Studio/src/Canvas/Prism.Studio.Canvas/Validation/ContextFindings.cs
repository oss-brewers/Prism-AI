using System.Globalization;

namespace Prism.Studio.Canvas.Validation;

/// <summary>Where a finding of Prism-RAG on a compiled template lands on the canvas (T10.2; L03, section 3.1, <c>CNV-701</c>).</summary>
/// <param name="NodeId">The node it came from; null for the document.</param>
/// <param name="Pointer">The pointer into the document: the node's place, then, where the origin points into the node, that pointer and what of
/// the template's pointer is below the part mapped; empty for the document itself.</param>
public sealed record LandedFinding(string? NodeId, string Pointer);

/// <summary>Maps a pointer into a compiled template back to the node and the pointer it came from, through the compiler's
/// <see cref="TemplateOrigin"/>s. A finding with no mapping lands on the document, never nowhere.</summary>
public static class ContextFindings
{
    private const string Prefix = "/templates/";

    /// <summary>The node and pointer a template pointer, <c>/templates/{index}{pointer}</c> as the context plane writes it, came from: the origin of
    /// that template whose pointer is the longest prefix of it, by whole segments, among those whose node is in the document; the document when
    /// there is none.</summary>
    public static LandedFinding Land(string? pointer, IReadOnlyList<TemplateOrigin> origins, CanvasDocument document)
    {
        ArgumentNullException.ThrowIfNull(origins);
        ArgumentNullException.ThrowIfNull(document);
        var nowhere = new LandedFinding(null, string.Empty);
        if (pointer is null || !pointer.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return nowhere;
        }

        var end = pointer.IndexOf('/', Prefix.Length);
        var indexText = end < 0 ? pointer[Prefix.Length..] : pointer[Prefix.Length..end];
        if (!int.TryParse(indexText, NumberStyles.None, CultureInfo.InvariantCulture, out var index))
        {
            return nowhere;
        }

        // The longest covering origin whose node is still in the document: a node removed since the compilation gives way to a coarser origin.
        var within = end < 0 ? string.Empty : pointer[end..];
        TemplateOrigin? best = null;
        string? place = null;
        foreach (var origin in origins.Where(o => o.Template == index && Covers(o.TemplatePointer, within)))
        {
            if ((best is null || origin.TemplatePointer.Length > best.TemplatePointer.Length) && Locate(document, origin.NodeId) is { } at)
            {
                best = origin;
                place = at;
            }
        }

        if (best is null || place is null)
        {
            return nowhere;
        }

        // An origin with a pointer into its node maps what is below its template pointer to what is below its node pointer; one without lands on the
        // node itself, since nothing says where in the node the rest came from.
        return new LandedFinding(best.NodeId, best.NodePointer.Length == 0 ? place : place + best.NodePointer + within[best.TemplatePointer.Length..]);
    }

    // A prefix by whole segments: "/stages/chunk" covers "/stages/chunk" and "/stages/chunk/size", not "/stages/chunker".
    private static bool Covers(string prefix, string pointer) =>
        prefix.Length == 0 || pointer == prefix || (pointer.StartsWith(prefix, StringComparison.Ordinal) && pointer[prefix.Length] == '/');

    // The node's place in the document, bodies included.
    private static string? Locate(CanvasDocument document, string id)
    {
        string? Search(CanvasGraph graph, string prefix)
        {
            for (var i = 0; i < graph.Nodes.Count; i++)
            {
                var node = graph.Nodes[i];
                var at = string.Create(CultureInfo.InvariantCulture, $"{prefix}/nodes/{i}");
                if (node.Id == id)
                {
                    return at;
                }

                if (node.Body is { } body && Search(body, at + "/body") is { } inner)
                {
                    return inner;
                }
            }

            return null;
        }

        return Search(document.Graph, string.Empty);
    }
}
