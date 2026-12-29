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

    /// <summary>Retrieves passages for a question from datasets of the binding, as the principal, with a pinned retrieval template where one is given
    /// (T10.5): what an agent's knowledge and a flow's retrieval node read. Prism-RAG applies the principal's grants on the datasets.</summary>
    /// <exception cref="PlaneException"><c>studio.context.unavailable</c> when Prism-RAG cannot be reached; <c>studio.auth.component_refused</c> when it
    /// refuses the principal.</exception>
    /// <remarks>A plane written before T10.5 answers <c>studio.plane.unsupported</c>.</remarks>
    ValueTask<ContextRetrieval> RetrieveAsync(Principal by, string binding, ContextRetrievalRequest request, CancellationToken ct) => throw Unsupported(nameof(RetrieveAsync));

    /// <summary>Searches a memory of the binding, by its identifier or its name, as the principal (T10.5).</summary>
    ValueTask<IReadOnlyList<ContextMemoryItem>> SearchMemoryAsync(Principal by, string binding, string memory, ContextMemoryQuery query, CancellationToken ct) =>
        throw Unsupported(nameof(SearchMemoryAsync));

    /// <summary>Writes the messages of an exchange to a memory of the binding, by its identifier or its name, as the principal; Prism-RAG extracts
    /// what it keeps on its own (T10.5).</summary>
    ValueTask WriteMemoryAsync(Principal by, string binding, string memory, IReadOnlyList<ContextMemoryMessage> messages, CancellationToken ct) =>
        throw Unsupported(nameof(WriteMemoryAsync));

    /// <summary>Writes the messages to a memory, sending the effect's idempotency key with the write (T10.6; L05, section 5): a flow's
    /// <c>memory-write</c> node. A plane that has no use for the key writes as <see cref="WriteMemoryAsync(Principal, string, string, IReadOnlyList{ContextMemoryMessage}, CancellationToken)"/> does.</summary>
    ValueTask WriteMemoryAsync(Principal by, string binding, string memory, IReadOnlyList<ContextMemoryMessage> messages, string? idempotencyKey, CancellationToken ct) =>
        WriteMemoryAsync(by, binding, memory, messages, ct);

    /// <summary>A cited answer to a question from datasets of the binding, as the principal, with a pinned retrieval template where one is given
    /// (T10.6; Prism-RAG's <c>POST /answers</c>): the events of its stream, in order, the last <c>answer.completed</c>. What a flow's <c>answer</c> node
    /// and a search app's summary read.</summary>
    /// <exception cref="PlaneException"><c>studio.context.unavailable</c> when Prism-RAG cannot be reached; Prism-RAG's error when the answer
    /// fails.</exception>
    /// <remarks>A plane written before T10.6 answers <c>studio.plane.unsupported</c>.</remarks>
    IAsyncEnumerable<ContextAnswerEvent> AnswerAsync(Principal by, string binding, ContextAnswerRequest request, CancellationToken ct) =>
        throw new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnsupported, "This context plane has no AnswerAsync: it was written before the context nodes of a flow (T10.6)."));

    private static PlaneException Unsupported(string member) =>
        new(StudioErrors.Create(StudioErrors.PlaneUnsupported, $"This context plane has no {member}: it was written before knowledge at run time (T10.5)."));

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
    /// <summary>The answer without its markers, which the citations' offsets count characters of; null where Prism-RAG gave none.</summary>
    public string? Text { get; init; }

    /// <summary>Statements that could not be attributed.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];
}

/// <summary>A retrieval (T10.5): a question over datasets, with the pinned retrieval template of a context layer.</summary>
/// <param name="Question">The question.</param>
/// <param name="Datasets">The datasets to search, by Prism-RAG's identifiers; at least one.</param>
public sealed record ContextRetrievalRequest(string Question, IReadOnlyList<string> Datasets)
{
    /// <summary>The retrieval template, <c>name@sha256:&lt;hex&gt;</c> as published; the strategy's defaults when null.</summary>
    public string? Template { get; init; }

    /// <summary>How many passages to return; the template's when null.</summary>
    public int? TopN { get; init; }

    /// <summary>The conversation before the question, oldest first, for the template's multi-turn rewrite (T10.6); none when null.</summary>
    public IReadOnlyList<ContextTurn>? History { get; init; }

    /// <summary>The documents to restrict the search to, by Prism-RAG's identifiers (T10.6); every document of the datasets when null.</summary>
    public IReadOnlyList<string>? Documents { get; init; }

    /// <summary>How many ranked passages to skip, for a page after the first (T10.6); none when null.</summary>
    public int? Offset { get; init; }
}

/// <summary>A turn of the conversation a question follows (T10.6).</summary>
/// <param name="Role"><c>user</c> or <c>assistant</c>.</param>
/// <param name="Text">What was said.</param>
public sealed record ContextTurn(string Role, string Text);

/// <summary>A question for a cited answer (T10.6): Prism-RAG retrieves from the datasets with the pinned template and writes the answer.</summary>
/// <param name="Question">The question.</param>
/// <param name="Datasets">The datasets to search, by Prism-RAG's identifiers; at least one.</param>
public sealed record ContextAnswerRequest(string Question, IReadOnlyList<string> Datasets)
{
    /// <summary>The retrieval template, <c>name@sha256:&lt;hex&gt;</c> as published; its <c>answer</c> section gives the answer's settings.</summary>
    public string? Template { get; init; }

    /// <summary>How many passages the answer is written from; the template's when null.</summary>
    public int? TopN { get; init; }

    /// <summary>The conversation before the question, oldest first; none when null.</summary>
    public IReadOnlyList<ContextTurn>? History { get; init; }

    /// <summary>The documents to restrict the search to; every document of the datasets when null.</summary>
    public IReadOnlyList<string>? Documents { get; init; }
}

/// <summary>One event of an answer's stream, as Prism-RAG sent it (T10.6): its type (<see cref="ContextAnswerEvents"/>) and its data.</summary>
/// <param name="Type">The event's type.</param>
/// <param name="Data">Its data, as Prism-RAG wrote it.</param>
public sealed record ContextAnswerEvent(string Type, JsonElement Data)
{
    /// <summary>The event's <c>text</c>: a delta's piece, or the completed answer; null when it has none.</summary>
    public string? Text => Data.ValueKind == JsonValueKind.Object && Data.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() : null;
}

/// <summary>The types of an answer's events (Prism-RAG's L10, section 4).</summary>
public static class ContextAnswerEvents
{
    /// <summary>The retrieval finished: its strategy and the sources it found.</summary>
    public const string RetrievalCompleted = "retrieval.completed";

    /// <summary>A piece of the answer.</summary>
    public const string ContentDelta = "content.delta";

    /// <summary>A piece of the model's reasoning.</summary>
    public const string ReasoningDelta = "reasoning.delta";

    /// <summary>The answer's citations.</summary>
    public const string Citations = "citations";

    /// <summary>The answer check removed sentences the passages do not support.</summary>
    public const string Revised = "answer.revised";

    /// <summary>The tokens read and written.</summary>
    public const string Usage = "usage";

    /// <summary>The answer, with its citations, sources and the sentences removed as unsupported: the last event.</summary>
    public const string Completed = "answer.completed";
}

/// <summary>What a retrieval found, best first.</summary>
/// <param name="Passages">The passages.</param>
public sealed record ContextRetrieval(IReadOnlyList<ContextPassage> Passages)
{
    /// <summary>The strategy that answered.</summary>
    public string? Strategy { get; init; }

    /// <summary>An answer the strategy produced itself, as an agentic retriever does.</summary>
    public string? Answer { get; init; }
}

/// <summary>A passage as Prism-RAG ranked it, with where it comes from.</summary>
/// <param name="Chunk">The chunk's identifier.</param>
/// <param name="Text">Its text.</param>
/// <param name="Dataset">Its dataset.</param>
/// <param name="Document">Its document.</param>
public sealed record ContextPassage(string Chunk, string Text, string Dataset, string Document)
{
    /// <summary>The document's name.</summary>
    public string? DocumentName { get; init; }

    /// <summary>The pages it comes from.</summary>
    public IReadOnlyList<int> Pages { get; init; } = [];

    /// <summary>Where on those pages, as the parser gave them; null without a layout.</summary>
    public JsonElement? Positions { get; init; }

    /// <summary>Its relevance.</summary>
    public double Score { get; init; }

    /// <summary>Where the document came from, for one a connector brought in.</summary>
    public Uri? Url { get; init; }

    /// <summary>Prism-RAG's signed handle of the passage, which a citation names it by.</summary>
    public string? Ref { get; init; }
}

/// <summary>A search of a memory.</summary>
/// <param name="Query">What to look for.</param>
public sealed record ContextMemoryQuery(string Query)
{
    /// <summary>How many items, 1 to 50; Prism-RAG's default when null.</summary>
    public int? TopN { get; init; }

    /// <summary>Only what is about this end user.</summary>
    public string? EndUser { get; init; }

    /// <summary>Only what this agent's runs wrote.</summary>
    public string? Agent { get; init; }
}

/// <summary>An item of a memory.</summary>
/// <param name="Id">Its identifier.</param>
/// <param name="Type"><c>semantic</c>, <c>episodic</c> or <c>procedural</c>.</param>
/// <param name="Content">What it says.</param>
public sealed record ContextMemoryItem(string Id, string Type, string Content);

/// <summary>A message to write to a memory.</summary>
/// <param name="Role"><c>user</c> or <c>assistant</c>.</param>
/// <param name="Content">What was said.</param>
public sealed record ContextMemoryMessage(string Role, string Content)
{
    /// <summary>The agent whose run said or heard it.</summary>
    public string? Agent { get; init; }

    /// <summary>The session it was said in.</summary>
    public string? Session { get; init; }

    /// <summary>The end user it is about.</summary>
    public string? EndUser { get; init; }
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
