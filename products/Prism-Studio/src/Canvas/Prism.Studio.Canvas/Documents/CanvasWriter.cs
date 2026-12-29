using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prism.Studio.Canvas;

/// <summary>Writes and hashes a design's document (T5.1; L03, section 1). The hash is the SHA-256 of the canonical form of a canvas document:
/// the arrays whose order never decides behaviour sorted, <c>layout</c> and the <c>x-ui</c> extension data left out, and so are the members a
/// reader fills in when absent. Two documents with the same hash give the same plans.</summary>
public static class CanvasWriter
{
    /// <summary>The document as JSON, with the properties it did not know written back.</summary>
    public static JsonObject ToJson(CanvasDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return JsonSerializer.SerializeToNode(document, CanvasJsonOptions.Default)!.AsObject();
    }

    /// <summary>The document as JSON text, as it is stored: its members in the model's order, its layout included.</summary>
    public static string Text(CanvasDocument document) => ToJson(document).ToJsonString(CanvasJsonOptions.Default);

    /// <summary>The canonical bytes of the document.</summary>
    public static byte[] CanonicalBytes(CanvasDocument document) => Canonical.Bytes(ToJson(document), CanonicalForm.CanvasDocument);

    /// <summary>The document's hash: lower-case hexadecimal, 64 characters.</summary>
    public static string Hash(CanvasDocument document) => Canonical.Hash(ToJson(document), CanonicalForm.CanvasDocument);

    /// <summary>The hash of a document as it was sent, without reading it into the model: the same value as <see cref="Hash(CanvasDocument)"/>
    /// of the document it reads as.</summary>
    public static string Hash(JsonNode document) => Canonical.Hash(document, CanonicalForm.CanvasDocument);
}
