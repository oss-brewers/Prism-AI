using System.Collections.Concurrent;
using System.Text.Json;
using PrismRag.Templates.Contracts;

namespace PrismRag.Templates.Engine;

/// <summary>
/// The JSON Schema of each kind (draft 2020-12), embedded in the module and served at <c>GET /catalog/templates</c>
/// (L04, section 1). The schemas of plugin options are not in them: they are joined at validation from the catalogue.
/// </summary>
internal static class TemplateSchemas
{
    private static readonly ConcurrentDictionary<TemplateKind, JsonElement> _schemas = new();

    /// <summary>The schema of a kind.</summary>
    /// <param name="kind">The kind.</param>
    public static JsonElement For(TemplateKind kind) => _schemas.GetOrAdd(kind, static kind =>
    {
        var name = $"PrismRag.Templates.Schemas.{kind.ToWire()}.schema.json";
        using var stream = typeof(TemplateSchemas).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The schema of the kind {kind.ToWire()} is not embedded ({name}).");
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.Clone();
    });
}
