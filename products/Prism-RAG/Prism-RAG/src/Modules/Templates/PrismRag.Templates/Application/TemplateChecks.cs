using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.Abstractions.Common;
using PrismRag.Templates.Contracts;
using PrismRag.Templates.Domain;
using PrismRag.Templates.Engine;

namespace PrismRag.Templates.Application;

/// <summary>
/// The form pass of the validation (L04, section 5, pass 1): the codes <c>TPL-101</c> to <c>TPL-104</c>. The passes that
/// need the store or the catalogue are run by <see cref="TemplateService"/> and the validator of C4.3.
/// </summary>
internal static class TemplateChecks
{
    /// <summary>The findings of the form pass for a document a route names by kind and name.</summary>
    public static List<TemplateFinding> Form(TemplateKind kind, string? name, JsonObject document, bool checkName = true)
    {
        var findings = new List<TemplateFinding>();
        var head = new TemplateDocument(document);

        if (head.Format is not { } format || !IsReadable(format))
        {
            findings.Add(Error("TPL-102", "/template", $"The format version must be '{TemplateKinds.FormatVersion}' or a later 1.x.", $"Set \"template\" to \"{TemplateKinds.FormatVersion}\"."));
        }

        if (head.Kind != kind)
        {
            findings.Add(Error("TPL-101", "/kind", $"The document's kind must be '{kind.ToWire()}', the kind its route names."));
        }

        var bytes = Encoding.UTF8.GetByteCount(document.ToJsonString());
        if (bytes > TemplateReader.MaxBytes || TemplateReader.Depth(document) > TemplateReader.MaxDepth)
        {
            findings.Add(Error("TPL-103", string.Empty, $"A template is at most {TemplateReader.MaxBytes / 1024} KB and nests at most {TemplateReader.MaxDepth} deep."));
        }

        if (checkName && head.Name is { } own && name is not null && !string.Equals(own, name, StringComparison.Ordinal))
        {
            findings.Add(Error("TPL-104", "/name", $"The document's name '{own}' is not the name its route gives, '{name}'.", "Remove \"name\", or give the route's."));
        }

        if (checkName && !Template.IsTenantName(name))
        {
            findings.Add(Error("TPL-104", "/name", "A template's name is lower-case words joined by hyphens, at most 64 characters, and does not start with 'builtin/'."));
        }

        if (head.Kind is { } documentKind)
        {
            findings.AddRange(Schema(documentKind, document));
        }

        return findings;
    }

    /// <summary>The faults of a document against its kind's JSON Schema, as <c>TPL-101</c> findings.</summary>
    public static IEnumerable<TemplateFinding> Schema(TemplateKind kind, JsonObject document)
    {
        var schema = TemplateSchemas.For(kind);
        using var value = JsonDocument.Parse(document.ToJsonString());
        foreach (var fault in JsonSchemaChecker.Check(schema, value.RootElement))
        {
            yield return Error("TPL-101", PointerOf(fault), fault);
        }
    }

    public static TemplateFinding Error(string code, string pointer, string message, string? fix = null) =>
        new(code, pointer, message) { Fix = fix };

    public static TemplateFinding Warning(string code, string pointer, string message, string? fix = null) =>
        new(code, pointer, message) { Severity = FindingSeverity.Warning, Fix = fix };

    /// <summary>Whether this engine reads a format version: the same major version, any minor one.</summary>
    public static bool IsReadable(string format) =>
        format.StartsWith("prism.rag/1.", StringComparison.Ordinal)
        && int.TryParse(format.AsSpan("prism.rag/1.".Length), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _);

    // The checker writes "'<pointer>' must …", or "The configuration …" for the root.
    private static string PointerOf(string fault)
    {
        if (fault.Length > 1 && fault[0] == '\'')
        {
            var end = fault.AsSpan(1).IndexOf('\'') + 1;
            if (end > 1)
            {
                var path = fault[1..end];
                return path[0] == '/' ? path : "/" + path.Replace('.', '/');
            }
        }

        return string.Empty;
    }
}
