using System.Text.Json;
using Prism.Studio.Canvas.Validation;
using Prism.Studio.Plans;

namespace Prism.Studio.Planes;

/// <summary>Prism-RAG, as Studio reaches it (L01, section 7; L06, section 7). Optional: without Prism-RAG, <c>NullContextPlane</c> is
/// registered and every member but <see cref="Bindings"/> is <c>studio.context.not_installed</c>.</summary>
public interface IContextPlane : IPlane
{
    /// <summary>The workspace's context bindings, as this process last read them.</summary>
    IReadOnlyList<string> Bindings(WorkspaceId workspace);

    /// <summary>Whether one binding's Prism-RAG answers, at which API version, and whether this Studio supports it (L06, section 8).</summary>
    ValueTask<PlaneHealth> CheckBindingAsync(Principal by, string binding, CancellationToken ct);

    /// <summary>The parsers, chunkers, enrichers, compilers, functions and strategies of a binding.</summary>
    ValueTask<ContextCatalogue> GetCatalogueAsync(Principal by, string binding, CancellationToken ct);

    /// <summary>Prism-RAG's validation of templates.</summary>
    ValueTask<IReadOnlyList<Finding>> ValidateTemplatesAsync(Principal by, string binding, IReadOnlyList<TemplateDocument> templates, CancellationToken ct);

    /// <summary>Runs a template on a sample, stage by stage.</summary>
    ValueTask<TemplateTestResult> TestTemplateAsync(Principal by, string binding, TemplateTestRequest request, CancellationToken ct);

    /// <summary>Stores skills, templates and the dataset, source and memory requests, each idempotent by content hash or by name; returns what
    /// Prism-RAG gave each: the templates' identities, the datasets' and memories' identifiers, the skills' versions, and the pins by identity.</summary>
    /// <exception cref="PlaneException"><c>studio.context.rejected</c> when Prism-RAG refuses a template, with its findings as fields by
    /// <c>/templates/{index}</c> pointers; <c>studio.context.unavailable</c> when it cannot be reached.</exception>
    ValueTask<ContextPublication> PublishAsync(Principal by, string binding, ContextPlan plan, CancellationToken ct);

    /// <summary>How many documents each dataset holds, which an activation that re-ingests every document would ingest again.</summary>
    ValueTask<IReadOnlyList<DatasetActivation>> PreviewActivationAsync(Principal by, string binding, IReadOnlyList<DatasetPin> pins, CancellationToken ct);

    /// <summary>Pins templates on datasets, and re-ingests when asked; answers, for each dataset, the documents whose configuration the pins changed
    /// and the ingestion runs started.</summary>
    ValueTask<IReadOnlyList<DatasetActivation>> ActivateAsync(Principal by, string binding, IReadOnlyList<DatasetPin> pins, ReapplyMode reapply, CancellationToken ct);

    /// <summary>Attributes the statements of an answer to the passages retrieved.</summary>
    ValueTask<CitationResult> AttributeCitationsAsync(Principal by, string binding, CitationRequest request, CancellationToken ct);

    /// <summary>Creates the workspace's tenant in the binding, with its limits.</summary>
    ValueTask EnsureTenantAsync(Principal by, string binding, ContextLimits limits, CancellationToken ct);

    /// <summary>Erases the workspace's tenant in the binding.</summary>
    ValueTask<ErasureReport> EraseTenantAsync(Principal by, string binding, CancellationToken ct);

    /// <summary>Forgets a person.</summary>
    ValueTask<ErasureReport> ForgetUserAsync(Principal by, string binding, string subject, CancellationToken ct);

    /// <summary>Forwards a request of the Context area to Prism-RAG (L06, section 7.2).</summary>
    ValueTask<ForwardedResponse> ForwardAsync(Principal by, string binding, ForwardedRequest request, CancellationToken ct);
}

/// <summary>What a binding offers.</summary>
public sealed record ContextCatalogue
{
    /// <summary>Parsers.</summary>
    public IReadOnlyList<ContextComponent> Parsers { get; init; } = [];

    /// <summary>Chunkers.</summary>
    public IReadOnlyList<ContextComponent> Chunkers { get; init; } = [];

    /// <summary>Enrichers.</summary>
    public IReadOnlyList<ContextComponent> Enrichers { get; init; } = [];

    /// <summary>Compilers.</summary>
    public IReadOnlyList<ContextComponent> Compilers { get; init; } = [];

    /// <summary>Supporting functions.</summary>
    public IReadOnlyList<ContextComponent> Functions { get; init; } = [];

    /// <summary>Retrieval strategies.</summary>
    public IReadOnlyList<ContextComponent> Strategies { get; init; } = [];

    /// <summary>The catalogue's entity tag.</summary>
    public string? ETag { get; init; }
}

/// <summary>One thing a binding offers, with the schema of its settings.</summary>
public sealed record ContextComponent(string Id, string Name)
{
    /// <summary>The JSON Schema of its settings.</summary>
    public JsonElement SettingsSchema { get; init; } = PlanJson.EmptyObject;

    /// <summary>Its version, where the catalogue gives one: a function is named as <c>id@version</c>.</summary>
    public string? Version { get; init; }

    /// <summary>Why it cannot be used in the bound deployment now, such as a strategy that needs Prism-Agents registered there; null when it can.</summary>
    public string? Unavailable { get; init; }
}

/// <summary>A template to try on a sample: a file's content, a text (for a retrieval template, the question), or a blob Prism-RAG holds.</summary>
/// <param name="Template">The template.</param>
public sealed record TemplateTestRequest(TemplateDocument Template)
{
    /// <summary>The sample file's content.</summary>
    public ReadOnlyMemory<byte>? SampleContent { get; init; }

    /// <summary>The sample file's name.</summary>
    public string? SampleName { get; init; }

    /// <summary>The sample file's media type.</summary>
    public string? SampleMediaType { get; init; }

    /// <summary>A text to try the template on; for a retrieval template, the question.</summary>
    public string? SampleText { get; init; }

    /// <summary>A blob's hash, of a blob Prism-RAG holds.</summary>
    public string? SampleBlob { get; init; }

    /// <summary>The datasets a retrieval template is tried against when it names none.</summary>
    public IReadOnlyList<string> Datasets { get; init; } = [];
}

/// <summary>The stages' results of trying a template.</summary>
public sealed record TemplateTestResult(IReadOnlyList<StageResult> Stages)
{
    /// <summary>Prism-RAG's findings.</summary>
    public IReadOnlyList<Finding> Findings { get; init; } = [];
}

/// <summary>One stage's result.</summary>
public sealed record StageResult(string Stage, JsonElement Output)
{
    /// <summary>Why it failed.</summary>
    public string? Error { get; init; }

    /// <summary><c>succeeded</c>, <c>failed</c> or <c>skipped</c>.</summary>
    public string Status { get; init; } = "succeeded";

    /// <summary>What the stage counted, such as pages and chunks.</summary>
    public IReadOnlyDictionary<string, long> Counters { get; init; } = new Dictionary<string, long>(StringComparer.Ordinal);

    /// <summary>How long it took.</summary>
    public long DurationMs { get; init; }

    /// <summary>What it warned of, without stopping.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>A stored template's identity.</summary>
public sealed record TemplateIdentity(string Kind, string Name, string Identity)
{
    /// <summary>The reference that pins this version: <c>name@sha256:&lt;hex&gt;</c>.</summary>
    public string Reference => Name + "@" + (Identity.StartsWith("sha256:", StringComparison.Ordinal) ? Identity : "sha256:" + Identity);
}

/// <summary>What a publication stored in Prism-RAG (L04, section 7, step 7): what the version of a context layer records.</summary>
public sealed record ContextPublication
{
    /// <summary>The templates, in the order they were stored, with their identities.</summary>
    public IReadOnlyList<TemplateIdentity> Templates { get; init; } = [];

    /// <summary>The datasets, by name, with Prism-RAG's identifier of each.</summary>
    public IReadOnlyDictionary<string, string> Datasets { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The memories, by name, with Prism-RAG's identifier of each.</summary>
    public IReadOnlyDictionary<string, string> Memories { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The skills, by name, with the version Prism-RAG stored each at.</summary>
    public IReadOnlyDictionary<string, string> Skills { get; init; } = new Dictionary<string, string>(StringComparer.Ordinal);

    /// <summary>The pins, by dataset identifier, each template by the reference of its stored version.</summary>
    public IReadOnlyList<DatasetPin> Pins { get; init; } = [];
}

/// <summary>One dataset's activation, or its preview.</summary>
/// <param name="Dataset">The dataset's identifier.</param>
public sealed record DatasetActivation(string Dataset)
{
    /// <summary>The documents the dataset holds.</summary>
    public long Documents { get; init; }

    /// <summary>The documents whose configuration the pins changed.</summary>
    public long Affected { get; init; }

    /// <summary>The ingestion runs started, which Prism-RAG follows as its own operation.</summary>
    public int Reingesting { get; init; }
}

/// <summary>Which documents an activation re-ingests.</summary>
public enum ReapplyMode
{
    /// <summary>Only documents that arrive from now on.</summary>
    NewDocuments,

    /// <summary>Every document.</summary>
    AllDocuments,
}

/// <summary>An answer and the passages it was made from.</summary>
public sealed record CitationRequest(string Text, IReadOnlyList<JsonElement> Passages);

/// <summary>Citations and their sources, as Prism-RAG gives them.</summary>
public sealed record CitationResult(JsonElement Citations, JsonElement Sources)
{
    /// <summary>Statements that could not be attributed.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>A workspace's limits in a binding.</summary>
public sealed record ContextLimits
{
    /// <summary>Documents.</summary>
    public long? Documents { get; init; }

    /// <summary>Storage.</summary>
    public long? StorageBytes { get; init; }

    /// <summary>Datasets.</summary>
    public int? Datasets { get; init; }

    /// <summary>Memories.</summary>
    public int? Memories { get; init; }

    /// <summary>Concurrent ingestion.</summary>
    public int? ConcurrentIngestion { get; init; }
}

/// <summary>A forwarded request; no web framework type.</summary>
public sealed record ForwardedRequest(string Method, string Path)
{
    /// <summary>The query string.</summary>
    public string? Query { get; init; }

    /// <summary>The headers on the allow-list.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];

    /// <summary>The body.</summary>
    public Stream? Body { get; init; }
}

/// <summary>A forwarded response.</summary>
public sealed record ForwardedResponse(int Status)
{
    /// <summary>The headers on the allow-list.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Headers { get; init; } = [];

    /// <summary>The body.</summary>
    public Stream? Body { get; init; }
}
