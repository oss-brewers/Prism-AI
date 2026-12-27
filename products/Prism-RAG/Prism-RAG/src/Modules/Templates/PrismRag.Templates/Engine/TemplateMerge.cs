using System.Text.Json.Nodes;
using PrismRag.Templates.Contracts;

namespace PrismRag.Templates.Engine;

/// <summary>
/// Inheritance (L04, section 3): a child's members replace its parent's, objects are merged member by member, a null in
/// the child removes the member, and lists are replaced, never concatenated. Members only in the parent are kept.
/// </summary>
internal static class TemplateMerge
{
    /// <summary>The parent with the child merged over it. Neither argument is changed.</summary>
    /// <param name="parent">The resolved parent.</param>
    /// <param name="child">The child, without its <c>extends</c>.</param>
    public static JsonObject Merge(JsonObject parent, JsonObject child)
    {
        ArgumentNullException.ThrowIfNull(parent);
        ArgumentNullException.ThrowIfNull(child);
        var result = (JsonObject)parent.DeepClone();
        MergeInto(result, child);
        return result;
    }

    /// <summary>
    /// The parent with the child merged over it by the rules of the kind: as <see cref="Merge(JsonObject, JsonObject)"/>,
    /// except that an ontology's <c>entityTypes</c> and <c>relationTypes</c> are merged by name, so that a domain
    /// ontology adds to the one it extends: a child's entry replaces the parent's entry of the same name, and the others
    /// are added after the parent's (L04, section 3, as refined on 2026-12-26).
    /// </summary>
    /// <param name="kind">The kind of both templates.</param>
    /// <param name="parent">The resolved parent.</param>
    /// <param name="child">The child, without its <c>extends</c>.</param>
    public static JsonObject Merge(TemplateKind kind, JsonObject parent, JsonObject child)
    {
        if (kind != TemplateKind.Ontology)
        {
            return Merge(parent, child);
        }

        var result = Merge(parent, child);
        foreach (var list in new[] { "entityTypes", "relationTypes" })
        {
            if (parent[list] is JsonArray inherited && child[list] is JsonArray own)
            {
                var merged = new JsonArray();
                var replaced = own.OfType<JsonObject>().Where(e => Name(e) is not null).ToDictionary(e => Name(e)!, StringComparer.Ordinal);
                foreach (var entry in inherited.OfType<JsonObject>())
                {
                    merged.Add((Name(entry) is { } name && replaced.TryGetValue(name, out var mine) ? mine : entry).DeepClone());
                }

                var names = inherited.OfType<JsonObject>().Select(Name).OfType<string>().ToHashSet(StringComparer.Ordinal);
                foreach (var entry in own.OfType<JsonObject>().Where(e => Name(e) is not { } n || !names.Contains(n)))
                {
                    merged.Add(entry.DeepClone());
                }

                result[list] = merged;
            }
        }

        return result;
    }

    private static string? Name(JsonObject entry) => entry["name"] is JsonValue value && value.TryGetValue<string>(out var name) ? name : null;

    private static void MergeInto(JsonObject target, JsonObject child)
    {
        foreach (var (name, value) in child)
        {
            if (value is null)
            {
                target.Remove(name);
            }
            else if (value is JsonObject childObject && target[name] is JsonObject targetObject)
            {
                MergeInto(targetObject, childObject);
            }
            else
            {
                target[name] = value.DeepClone();
            }
        }
    }

    /// <summary>
    /// Where a pointer of the merged document came from (L04, section 5): the pointer itself when the child wrote that
    /// member; the deepest member above it that the child wrote as a whole (a list or a value replaces the parent's);
    /// otherwise <c>/extends</c>, since the fault was inherited.
    /// </summary>
    /// <param name="child">The child as its author wrote it.</param>
    /// <param name="pointer">A JSON Pointer into the merged document.</param>
    public static string MapPointer(JsonObject child, string pointer)
    {
        ArgumentNullException.ThrowIfNull(child);
        ArgumentNullException.ThrowIfNull(pointer);
        if (pointer.Length == 0)
        {
            return pointer;
        }

        JsonNode? node = child;
        var written = string.Empty;
        var whole = false;
        foreach (var raw in pointer.TrimStart('/').Split('/'))
        {
            var token = raw.Replace("~1", "/", StringComparison.Ordinal).Replace("~0", "~", StringComparison.Ordinal);
            if (node is JsonObject obj && obj.TryGetPropertyValue(token, out var next) && next is not null)
            {
                node = next;
                written += "/" + raw;
                continue;
            }

            // A list replaces the parent's whole, so everything in a list the child wrote is the child's.
            if (node is JsonArray list && int.TryParse(token, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var index) && index < list.Count && list[index] is { } item)
            {
                node = item;
                written += "/" + raw;
                whole = true;
                continue;
            }

            // The child stops here. If what it wrote at this point is a whole value (a list, an item of one, or a value
            // rather than an object merged member by member), the fault lies in it; otherwise the member came from the parent.
            return (node is JsonObject && !whole) || written.Length == 0 ? (child.ContainsKey("extends") ? "/extends" : pointer) : written;
        }

        return pointer;
    }
}
