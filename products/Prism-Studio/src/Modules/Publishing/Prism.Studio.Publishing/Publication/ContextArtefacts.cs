using System.Text.Json;
using System.Text.Json.Serialization;
using Prism.Studio.Canvas.Compilation;
using Prism.Studio.Planes;
using Prism.Studio.Plans;

namespace Prism.Studio.Publishing.Publication;

/// <summary>What a context layer's version holds in <c>design_versions.artefacts</c> (T10.4; L04, sections 7 and 10): its binding, the identities of the
/// templates Prism-RAG stored, the datasets', memories' and skills' identities, and the pins an activation sets. A context layer has nothing for the
/// runtime pack to build, so nothing of it is in <c>published_artefacts</c>; its <c>artefacts</c> are an object where another kind's are a list.</summary>
public sealed record ContextArtefacts
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    /// <summary>The context binding.</summary>
    public required string Binding { get; init; }

    /// <summary>The templates, in the order they were stored, with their identities.</summary>
    public IReadOnlyList<TemplateRecord> Templates { get; init; } = [];

    /// <summary>The datasets, by name, with Prism-RAG's identifier of each.</summary>
    public IReadOnlyDictionary<string, string> Datasets { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The memories, by name, with Prism-RAG's identifier of each.</summary>
    public IReadOnlyDictionary<string, string> Memories { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The skills, by name, with the version Prism-RAG stored each at.</summary>
    public IReadOnlyDictionary<string, string> Skills { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The ingestion templates each dataset pins, by dataset identifier, each by the reference of its stored version.</summary>
    public IReadOnlyList<PinRecord> Pins { get; init; } = [];

    /// <summary>The reference of the layer's first retrieval template, which an agent or a node attached to the layer retrieves with.</summary>
    [JsonIgnore]
    public string? Retrieval => Templates.FirstOrDefault(t => t.Kind == "retrieval")?.Reference;

    /// <summary>The pins, as the context plane takes them.</summary>
    [JsonIgnore]
    public IReadOnlyList<DatasetPin> DatasetPins => [.. Pins.Select(p => new DatasetPin(p.Dataset) { Templates = p.Templates })];

    /// <summary>What a publication stored.</summary>
    public static ContextArtefacts Of(string binding, ContextPublication publication)
    {
        ArgumentNullException.ThrowIfNull(publication);
        return new ContextArtefacts
        {
            Binding = binding,
            Templates = [.. publication.Templates.Select(t => new TemplateRecord(t.Kind, t.Name, t.Identity))],
            Datasets = new SortedDictionary<string, string>(publication.Datasets.ToDictionary(), StringComparer.Ordinal),
            Memories = new SortedDictionary<string, string>(publication.Memories.ToDictionary(), StringComparer.Ordinal),
            Skills = new SortedDictionary<string, string>(publication.Skills.ToDictionary(), StringComparer.Ordinal),
            Pins = [.. publication.Pins.Select(p => new PinRecord(p.Dataset, p.Templates))],
        };
    }

    /// <summary>The JSON a version stores.</summary>
    public string ToJson() => JsonSerializer.Serialize(this, Json);

    /// <summary>Reads a version's <c>artefacts</c>: null when they are another kind's list.</summary>
    public static ContextArtefacts? Read(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Object ? JsonSerializer.Deserialize<ContextArtefacts>(json, Json) : null;
    }

    /// <summary>The layer as an agent or a flow that attaches it is compiled with (L04, section 8, the row <c>catalogue:context</c>).</summary>
    public ResolvedContextLayer Resolved(string slug) => new(slug, Binding)
    {
        Retrieval = Retrieval,
        Datasets = [.. Datasets.Values.Order(StringComparer.Ordinal)],
        Memories = [.. Memories.Values.Order(StringComparer.Ordinal)],
    };
}

/// <summary>A stored template.</summary>
/// <param name="Kind">Its kind.</param>
/// <param name="Name">Its name.</param>
/// <param name="Identity">The identity Prism-RAG gave its version.</param>
public sealed record TemplateRecord(string Kind, string Name, string Identity)
{
    /// <summary>The reference that pins this version.</summary>
    [JsonIgnore]
    public string Reference => new TemplateIdentity(Kind, Name, Identity).Reference;
}

/// <summary>A dataset's pins.</summary>
/// <param name="Dataset">The dataset's identifier.</param>
/// <param name="Templates">The references of its ingestion templates, in the order they are tried.</param>
public sealed record PinRecord(string Dataset, IReadOnlyList<string> Templates);
