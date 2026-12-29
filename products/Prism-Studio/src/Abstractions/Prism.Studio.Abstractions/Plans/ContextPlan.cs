using System.Text.Json;

namespace Prism.Studio.Plans;

/// <summary>What the context compiler returns and the publication sends to Prism-RAG (L01, section 5.3; L04, section 6). Not stored as an artefact.</summary>
public sealed record ContextPlan
{
    /// <summary>The context binding it is for.</summary>
    public required string Binding { get; init; }

    /// <summary>The datasets to create or use.</summary>
    public IReadOnlyList<DatasetRequest> Datasets { get; init; } = [];

    /// <summary>The sources to connect.</summary>
    public IReadOnlyList<SourceRequest> Sources { get; init; } = [];

    /// <summary>The memories.</summary>
    public IReadOnlyList<MemoryRequest> Memories { get; init; } = [];

    /// <summary>Ingestion, extraction, compilation and retrieval templates.</summary>
    public IReadOnlyList<TemplateDocument> Templates { get; init; } = [];

    /// <summary>The skills the templates name, with their files.</summary>
    public IReadOnlyList<SkillPackage> Skills { get; init; } = [];

    /// <summary>Which ingestion templates each dataset pins, in order.</summary>
    public IReadOnlyList<DatasetPin> Pins { get; init; } = [];
}

/// <summary>A template of Prism-RAG, in its own form.</summary>
/// <param name="Kind"><c>ingestion</c>, <c>extraction</c>, <c>compilation</c> or <c>retrieval</c>.</param>
/// <param name="Name">The template's name.</param>
/// <param name="Body">The template, as Prism-RAG's template format writes it.</param>
public sealed record TemplateDocument(string Kind, string Name, JsonElement Body)
{
    /// <summary>The identity Prism-RAG gave it, once stored.</summary>
    public string? Identity { get; init; }
}

/// <summary>A dataset to create, or an existing one to use.</summary>
public sealed record DatasetRequest(string Name)
{
    /// <summary>The embedding model of a new dataset.</summary>
    public string? EmbeddingModel { get; init; }

    /// <summary>An existing dataset's identifier.</summary>
    public string? Existing { get; init; }
}

/// <summary>A source of a dataset: a connector with its settings and schedule.</summary>
public sealed record SourceRequest(string Dataset, string Connector)
{
    /// <summary>The connector's settings.</summary>
    public JsonElement Settings { get; init; } = PlanJson.EmptyObject;

    /// <summary>How often it synchronises, as a cron expression.</summary>
    public string? Schedule { get; init; }
}

/// <summary>A memory, with the extraction template that replaces the built-in one where given.</summary>
public sealed record MemoryRequest(string Name)
{
    /// <summary>The extraction template's name.</summary>
    public string? Extraction { get; init; }

    /// <summary>The memory's own settings, as the canvas holds them: what is extracted, how long it is kept.</summary>
    public JsonElement Settings { get; init; } = PlanJson.EmptyObject;
}

/// <summary>A skill at a version, with its files by content hash.</summary>
public sealed record SkillPackage(string Name, string Version)
{
    /// <summary>The files: path and blob hash.</summary>
    public IReadOnlyList<SkillFile> Files { get; init; } = [];
}

/// <summary>A file of a skill.</summary>
public sealed record SkillFile(string Path, string Hash, string Role)
{
    /// <summary>The file's bytes, read from Studio's blobs by the publication that sends the skill to Prism-RAG; never serialised.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public ReadOnlyMemory<byte>? Content { get; init; }
}

/// <summary>The ingestion templates a dataset pins, in order.</summary>
public sealed record DatasetPin(string Dataset)
{
    /// <summary>The templates, in the order their routes are tried: their names (or references) as the compiler writes them, their identities once
    /// stored.</summary>
    public IReadOnlyList<string> Templates { get; init; } = [];
}
