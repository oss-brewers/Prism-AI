using System.Text.Json.Nodes;
using PrismRag.Templates.Contracts;

namespace PrismRag.Templates.Engine;

/// <summary>A built-in template as the product ships it (L04, section 7).</summary>
/// <param name="Kind">Its kind.</param>
/// <param name="Reference">Its reference, <c>builtin/&lt;name&gt;@&lt;version&gt;</c>.</param>
/// <param name="Document">The document as written, with its <c>extends</c>.</param>
internal sealed record BuiltinTemplate(TemplateKind Kind, TemplateReference Reference, TemplateDocument Document);

/// <summary>
/// The built-in templates: YAML files embedded under <c>Builtin/templates/&lt;kind&gt;/</c>. A built-in template's
/// version is part of the product: every file is version 1 until it changes, and a changed one is a new file with a
/// higher version (<c>name.v2.yaml</c>), so that old versions keep resolving. The migrator upserts them as rows of the
/// tenant <c>$builtin</c> (C4.4); until then they are resolved from here.
/// </summary>
internal static class BuiltinTemplates
{
    private const string Prefix = "PrismRag.Templates.Builtin.";

    private static readonly Lazy<List<BuiltinTemplate>> _all = new(Load);

    /// <summary>Every built-in template.</summary>
    public static IReadOnlyList<BuiltinTemplate> All => _all.Value;

    /// <summary>The built-in template a reference names, if any.</summary>
    /// <param name="kind">The kind looked for.</param>
    /// <param name="reference">A built-in reference with a version.</param>
    public static BuiltinTemplate? Find(TemplateKind kind, TemplateReference reference) =>
        All.FirstOrDefault(t => t.Kind == kind && t.Reference.Name == reference.Name && t.Reference.Version == reference.Version);

    /// <summary>
    /// A built-in template resolved: its <c>extends</c> (another built-in) merged in by the rules of its kind. Pinning by
    /// identity is the store's work (C4.2); built-in parents are named with a version, so the result is stable.
    /// </summary>
    /// <param name="template">The template.</param>
    public static JsonObject Resolve(BuiltinTemplate template)
    {
        ArgumentNullException.ThrowIfNull(template);
        var own = (JsonObject)template.Document.Root.DeepClone();
        if (template.Document.Extends is not { } extends)
        {
            return own;
        }

        var parentReference = TemplateReference.Parse(extends);
        var parent = Find(template.Kind, parentReference)
            ?? throw new InvalidOperationException($"The built-in template {template.Reference} extends {extends}, which is not a built-in template of its kind.");
        own.Remove("extends");
        return TemplateMerge.Merge(template.Kind, Resolve(parent), own);
    }

    private static List<BuiltinTemplate> Load()
    {
        var assembly = typeof(BuiltinTemplates).Assembly;
        var result = new List<BuiltinTemplate>();
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith(Prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            // PrismRag.Templates.Builtin.<kind>.<name>[.v<version>]
            var rest = name[Prefix.Length..];
            var dot = rest.IndexOf('.', StringComparison.Ordinal);
            if (!TemplateKinds.TryParse(rest[..dot], out var kind))
            {
                throw new InvalidOperationException($"The built-in template {name} is not under a kind's folder.");
            }

            var file = rest[(dot + 1)..];
            var version = 1;
            var versionAt = file.LastIndexOf(".v", StringComparison.Ordinal);
            if (versionAt > 0 && int.TryParse(file[(versionAt + 2)..], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var v))
            {
                version = v;
                file = file[..versionAt];
            }

            using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            var document = TemplateReader.Read(reader.ReadToEnd());
            result.Add(new BuiltinTemplate(kind, new TemplateReference(file, true, version, null), document));
        }

        return result;
    }
}
