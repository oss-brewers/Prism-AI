using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Prism.Studio.Canvas.Compilation;

/// <summary>What Studio knows of the form of a Prism-RAG template (format <c>prism.rag/1.0</c>), and no more: the names it gives templates, the
/// identity Prism-RAG gives one, and the merge of one object over another that its inheritance uses (T10.3). Nothing here reads a template's
/// meaning.</summary>
public static class TemplateForm
{
    /// <summary>The format every template is written in.</summary>
    public const string Format = "prism.rag/1.0";

    /// <summary>The kinds of template a context layer compiles to, in the order they are sent: a template is sent after those it names.</summary>
    public static IReadOnlyList<string> Kinds { get; } = ["extraction", "compilation", "ingestion", "retrieval"];

    /// <summary>The members of a template that are not part of its identity.</summary>
    public static IReadOnlyList<string> Unidentified { get; } = ["name", "description", "labels"];

    /// <summary>The name of a node's template: <c>&lt;design&gt;-&lt;node id&gt;</c>, lower-case letters, digits and hyphens, at most 64; a longer one is
    /// cut and ends with eight characters of the node id's hash.</summary>
    public static string Name(string design, string nodeId)
    {
        ArgumentNullException.ThrowIfNull(design);
        ArgumentNullException.ThrowIfNull(nodeId);
        var text = new StringBuilder(design.Length + nodeId.Length + 1);
        foreach (var c in $"{design}-{nodeId}".ToLowerInvariant())
        {
            text.Append(c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-' ? c : '-');
        }

        var name = text.ToString();
        return name.Length <= 64 ? name : $"{name[..55]}-{Canonical.Hash(JsonValue.Create(nodeId))[..8]}";
    }

    /// <summary>A template's identity as Prism-RAG computes it from the resolved form: the SHA-256 of its canonical JSON, without its name,
    /// description and labels and without null members, in lower-case hexadecimal.</summary>
    public static string Identity(JsonElement template)
    {
        if (JsonNode.Parse(template.GetRawText()) is not JsonObject body)
        {
            return Canonical.Hash(JsonNode.Parse(template.GetRawText()));
        }

        foreach (var member in Unidentified)
        {
            body.Remove(member);
        }

        return Canonical.Hash(body);
    }

    /// <summary>Merges a patch over an object as a template's inheritance does: objects member by member, a null member removed, any other value
    /// (a list included) replacing the one below it.</summary>
    public static void Merge(JsonObject target, JsonObject patch)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(patch);
        foreach (var (key, value) in patch.ToList())
        {
            if (value is null)
            {
                target.Remove(key);
            }
            else if (value is JsonObject inner && target[key] is JsonObject below)
            {
                Merge(below, inner);
            }
            else
            {
                target[key] = value.DeepClone();
            }
        }
    }

    /// <summary>The patch that <see cref="Merge"/> turns <paramref name="current"/> into <paramref name="target"/> with; empty when they are equal.
    /// Null members of the target count as absent.</summary>
    public static JsonObject Difference(JsonObject target, JsonObject current)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(current);
        var patch = new JsonObject();
        foreach (var (key, value) in target)
        {
            if (value is null)
            {
                continue;
            }

            if (!current.TryGetPropertyValue(key, out var below) || below is null)
            {
                patch[key] = value.DeepClone();
            }
            else if (value is JsonObject inner && below is JsonObject lower)
            {
                if (Difference(inner, lower) is { Count: > 0 } nested)
                {
                    patch[key] = nested;
                }
            }
            else if (Canonical.Text(value) != Canonical.Text(below))
            {
                patch[key] = value.DeepClone();
            }
        }

        foreach (var (key, value) in current)
        {
            if (value is not null && (!target.TryGetPropertyValue(key, out var there) || there is null))
            {
                patch[key] = null;
            }
        }

        return patch;
    }
}
