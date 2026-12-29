using System.Text.Json;
using System.Text.Json.Nodes;

namespace PrismRag.Templates.Contracts;

/// <summary>The kinds of template (L04, section 1; ontology and profile added by ADR-R14).</summary>
public enum TemplateKind
{
    /// <summary>How a document is parsed, chunked, enriched, extracted from, compiled, embedded and indexed.</summary>
    Ingestion = 0,

    /// <summary>What a model extracts from chunks, documents, a dataset or messages, under a schema.</summary>
    Extraction = 1,

    /// <summary>Which compilers build knowledge from documents and datasets.</summary>
    Compilation = 2,

    /// <summary>How a question is answered from datasets: the strategy, its settings and the answer.</summary>
    Retrieval = 3,

    /// <summary>The vocabulary of a domain: entity types, relation types and their attributes (RAG-ONT-1).</summary>
    Ontology = 4,

    /// <summary>A whole RAG architecture by reference, with the parameters a user may set (RAG-PRF-1).</summary>
    Profile = 5,
}

/// <summary>Reads and writes the wire names of <see cref="TemplateKind"/>.</summary>
public static class TemplateKinds
{
    /// <summary>The format version every template declares in its <c>template</c> property.</summary>
    public const string FormatVersion = "prism.rag/1.0";

    /// <summary>Every kind, in order.</summary>
    public static IReadOnlyList<TemplateKind> All { get; } = Enum.GetValues<TemplateKind>();

    /// <summary>The kind's wire name, in lower case.</summary>
    /// <param name="kind">The kind.</param>
    public static string ToWire(this TemplateKind kind) => kind switch
    {
        TemplateKind.Ingestion => "ingestion",
        TemplateKind.Extraction => "extraction",
        TemplateKind.Compilation => "compilation",
        TemplateKind.Retrieval => "retrieval",
        TemplateKind.Ontology => "ontology",
        TemplateKind.Profile => "profile",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a template kind."),
    };

    /// <summary>Reads a kind's wire name.</summary>
    /// <param name="value">The wire name.</param>
    /// <param name="kind">The kind, when the name is one.</param>
    public static bool TryParse(string? value, out TemplateKind kind)
    {
        foreach (var candidate in All)
        {
            if (string.Equals(candidate.ToWire(), value, StringComparison.Ordinal))
            {
                kind = candidate;
                return true;
            }
        }

        kind = default;
        return false;
    }
}

/// <summary>
/// A template as its author wrote it: a JSON object with the common head (<c>template</c>, <c>kind</c>, <c>name</c>,
/// <c>description</c>, <c>extends</c>, <c>labels</c>) and the body of its kind (L04, section 1). The document is kept as a
/// JSON tree so that properties a later minor version adds are preserved.
/// </summary>
public sealed class TemplateDocument
{
    /// <summary>The members of the head, which every kind has.</summary>
    public static IReadOnlySet<string> HeadMembers { get; } = new HashSet<string>(["template", "kind", "name", "description", "extends", "labels"], StringComparer.Ordinal);

    /// <summary>The members left out of the identity: they describe the template and change nothing it does.</summary>
    public static IReadOnlySet<string> DescriptiveMembers { get; } = new HashSet<string>(["name", "description", "labels"], StringComparer.Ordinal);

    /// <summary>Wraps a JSON object.</summary>
    /// <param name="root">The document.</param>
    public TemplateDocument(JsonObject root)
    {
        Root = root ?? throw new ArgumentNullException(nameof(root));
    }

    /// <summary>The whole document.</summary>
    public JsonObject Root { get; }

    /// <summary>The format version, such as <c>prism.rag/1.0</c>.</summary>
    public string? Format => Text("template");

    /// <summary>The kind, when the document names a known one.</summary>
    public TemplateKind? Kind => TemplateKinds.TryParse(Text("kind"), out var kind) ? kind : null;

    /// <summary>The name, if the document carries it.</summary>
    public string? Name => Text("name");

    /// <summary>The description, if any.</summary>
    public string? Description => Text("description");

    /// <summary>The reference to the parent template, if any.</summary>
    public string? Extends => Text("extends");

    /// <summary>The labels, if any.</summary>
    public IReadOnlyDictionary<string, string> Labels =>
        Root["labels"] is JsonObject labels
            ? labels.Where(pair => pair.Value is JsonValue).ToDictionary(pair => pair.Key, pair => pair.Value!.ToString(), StringComparer.Ordinal)
            : new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>A deep copy of the document.</summary>
    public TemplateDocument Clone() => new((JsonObject)Root.DeepClone());

    /// <summary>The document as a JSON element.</summary>
    public JsonElement ToElement() => JsonSerializer.SerializeToElement(Root);

    private string? Text(string member) => Root[member] is JsonValue value && value.TryGetValue<string>(out var text) ? text : null;
}

/// <summary>The identifier of a published template version.</summary>
/// <param name="Value">The identifier.</param>
public readonly record struct TemplateVersionId(Guid Value)
{
    /// <summary>A new time-ordered identifier.</summary>
    public static TemplateVersionId New() => new(Guid.CreateVersion7());

    /// <inheritdoc />
    public override string ToString() => Value.ToString();
}

/// <summary>A published template version, resolved: <c>extends</c> merged in, every reference pinned (L01, section 4.4).</summary>
/// <param name="Id">The version's identifier.</param>
/// <param name="Kind">The kind.</param>
/// <param name="Name">The template's name.</param>
/// <param name="Version">The version's number.</param>
/// <param name="Identity">The SHA-256 of the canonical form, without the descriptive members.</param>
/// <param name="Document">The resolved document.</param>
public sealed record ResolvedTemplate(TemplateVersionId Id, TemplateKind Kind, string Name, int Version, string Identity, JsonElement Document);
