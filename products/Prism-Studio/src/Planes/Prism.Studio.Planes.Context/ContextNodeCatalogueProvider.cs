using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Prism.Studio.Canvas;
using Prism.Studio.Canvas.Nodes;
using Prism.Studio.Nodes;

namespace Prism.Studio.Planes.Context;

/// <summary>The node catalogue as a context layer bound to a Prism-RAG draws it (T10.2; design 03, sections 3 and 7; L10, section 6.4). The node
/// types of the context canvas are Studio's own descriptors (<c>dataset</c>, <c>source</c>, <c>route</c>, the stages <c>parse</c>, <c>chunk</c>,
/// <c>enrich</c>, <c>extract</c>, <c>compile</c>, <c>embed</c>, <c>index</c>, <c>function</c> as an attachment of a stage, <c>strategy</c>,
/// <c>answer-settings</c>, <c>memory</c>), and the choices of those that name a plugin are made from the binding's catalogue: each parser,
/// chunker, enricher, compiler, function and strategy becomes a choice (<c>x-options-from</c>, with a <c>oneOf</c> of the identifiers and their
/// names), and each, but a function, brings its settings as a field of its own, named by its identifier and shown only while it is the one chosen
/// (<c>x-visible-when</c>, a rule whose <c>left</c> is the name of the sibling field that chooses). A plugin added to Prism-RAG therefore appears
/// with no change to Studio (STU-CTX-10). The descriptors keep their lane and column in <c>uiHints</c>.</summary>
/// <param name="inner">The deployment's catalogue, without Prism-RAG.</param>
/// <param name="plane">The context plane, which caches the binding's catalogue for a minute by its entity tag.</param>
public sealed class ContextNodeCatalogueProvider(INodeCatalogueProvider inner, IContextPlane plane) : INodeCatalogueProvider
{
    /// <summary>The node types whose choices come from the catalogue: the type, the field that chooses, the catalogue's part, and whether each
    /// choice brings its settings. A function's schema is its input, not settings: it is chosen and attached, and configured by its use.</summary>
    private static readonly (string Type, string Field, string Route, Func<ContextCatalogue, IReadOnlyList<ContextComponent>> Part, bool Sections)[] Assembled =
    [
        ("parse", "parser", "parsers", c => c.Parsers, true),
        ("chunk", "chunker", "chunkers", c => c.Chunkers, true),
        ("enrich", "enricher", "enrichers", c => c.Enrichers, true),
        ("compile", "compiler", "compilers", c => c.Compilers, true),
        ("function", "function", "functions", c => c.Functions, false),
        ("strategy", "strategy", "strategies", c => c.Strategies, true),
    ];

    private const int Kept = 64;

    private readonly ConcurrentDictionary<string, NodeCatalogue> _byTag = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public NodeCatalogue Catalogue => inner.Catalogue;

    /// <inheritdoc />
    public async ValueTask<NodeCatalogue> CatalogueForAsync(Principal by, string? binding, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (string.IsNullOrEmpty(binding) || !plane.IsAvailable)
        {
            return inner.Catalogue;
        }

        var offered = await plane.GetCatalogueAsync(by, binding, ct);
        if (offered.ETag is { } tag && _byTag.TryGetValue(tag, out var made))
        {
            return made;
        }

        made = Assemble(inner.Catalogue, offered);
        if (offered.ETag is { } key)
        {
            if (_byTag.Count >= Kept)
            {
                _byTag.Clear();
            }

            _byTag[key] = made;
        }

        return made;
    }

    /// <summary>A catalogue whose context node types are made from what a binding offers; every other type as it was.</summary>
    public static NodeCatalogue Assemble(NodeCatalogue catalogue, ContextCatalogue offered)
    {
        ArgumentNullException.ThrowIfNull(catalogue);
        ArgumentNullException.ThrowIfNull(offered);
        return new NodeCatalogue(catalogue.Descriptors.Select(d => d.Kinds.Contains(CanvasKind.Context) ? Describe(d, offered) : d));
    }

    /// <summary>One context node type as a binding's catalogue makes it; a type that names no plugin, or one not Studio's, unchanged.</summary>
    public static NodeDescriptor Describe(NodeDescriptor descriptor, ContextCatalogue offered)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        ArgumentNullException.ThrowIfNull(offered);
        var index = Array.FindIndex(Assembled, a => a.Type == descriptor.TypeId);
        if (index < 0 || descriptor.Provider != "studio")
        {
            return descriptor;
        }

        var (_, field, route, part, sections) = Assembled[index];
        var components = part(offered);
        var schema = JsonNode.Parse(descriptor.ConfigSchema.GetRawText()) as JsonObject ?? new JsonObject { ["type"] = "object" };
        if (schema["properties"] is not JsonObject properties)
        {
            schema["properties"] = properties = new JsonObject();
        }

        var builtIn = properties.Select(p => p.Key).ToHashSet(StringComparer.Ordinal);
        if (properties[field] is not JsonObject chooser)
        {
            properties[field] = chooser = new JsonObject { ["type"] = "string" };
        }

        chooser["x-options-from"] = "context:" + route;

        // The choices: exactly what the binding offers, with the name a person reads. One the deployment cannot use now is offered with why not,
        // so that a layer that names it is told so by pass 7 (CNV-703, CNV-701) rather than by a missing choice.
        chooser.Remove("enum");
        chooser.Remove("oneOf");
        if (components.Count > 0)
        {
            // A function is chosen at its version, id@version, which the template names it by: a function's behaviour must not change under a
            // template (T10.3), so the canvas holds the pin the builder chose.
            chooser["oneOf"] = new JsonArray([.. components.Select(c =>
            {
                var choice = new JsonObject { ["const"] = !sections && c.Version is { Length: > 0 } version ? $"{c.Id}@{version}" : c.Id, ["title"] = c.Name };
                if (c.Unavailable is { } reason)
                {
                    choice["description"] = "Not available: " + reason;
                }

                return (JsonNode)choice;
            })]);
        }

        if (chooser["default"] is JsonValue fallback && (!fallback.TryGetValue<string>(out var id) || components.All(c => c.Id != id)))
        {
            chooser.Remove("default");
        }

        if (sections)
        {
            foreach (var component in components.Where(c => c.Id != field && !builtIn.Contains(c.Id) && !properties.ContainsKey(c.Id)))
            {
                properties[component.Id] = Section(field, component);
            }
        }

        return descriptor with
        {
            Provider = "prism-rag",
            ConfigSchema = JsonElement.Parse(schema.ToJsonString()),
        };
    }

    // A plugin's settings as a field of the node: its own schema, without annotations Studio does not know, shown while the plugin is the one chosen.
    private static JsonObject Section(string field, ContextComponent component)
    {
        var section = component.SettingsSchema.ValueKind == JsonValueKind.Object ? (JsonObject)JsonNode.Parse(component.SettingsSchema.GetRawText())! : new JsonObject();
        section.Remove("$schema");
        section.Remove("$id");
        Clean(section);
        if (section["type"] is null)
        {
            section["type"] = "object";
        }

        section["title"] ??= component.Name + " settings";
        section["x-visible-when"] = new JsonObject
        {
            ["all"] = new JsonArray(new JsonObject { ["left"] = field, ["operator"] = "equals", ["right"] = component.Id }),
        };
        return section;
    }

    private static void Clean(JsonNode? node)
    {
        switch (node)
        {
            case JsonObject obj:
                foreach (var name in obj.Select(p => p.Key).Where(k => k.StartsWith("x-", StringComparison.Ordinal) && !SchemaAnnotations.Known.Contains(k)).ToList())
                {
                    obj.Remove(name);
                }

                foreach (var (_, value) in obj)
                {
                    Clean(value);
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    Clean(item);
                }

                break;
        }
    }
}
