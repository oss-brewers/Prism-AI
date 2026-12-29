using System.Text.Json;
using System.Text.Json.Nodes;
using PrismRag.SharedKernel;

namespace PrismRag.Templates.Contracts;

/// <summary>A piece of content an extraction reads: a chunk, or a message.</summary>
/// <param name="Id">Its identifier, which the extracted items name as their sources.</param>
/// <param name="Text">Its text.</param>
public sealed record ExtractionSource(string Id, string Text)
{
    /// <summary>Its pages, for a chunk.</summary>
    public IReadOnlyList<int> Pages { get; init; } = [];

    /// <summary>Its heading path, for a chunk; the outline selection reads it.</summary>
    public IReadOnlyList<string> HeadingPath { get; init; } = [];

    /// <summary>Its kind: <c>text</c>, <c>table</c>, <c>qa</c>, <c>whole</c>, or <c>message</c>.</summary>
    public string Kind { get; init; } = "text";
}

/// <summary>Keeps extraction results by key (L06, section 1.1), such as the ingestion's enrichment cache under <c>x:</c>.</summary>
public interface IExtractionCache
{
    /// <summary>The value kept under the key, or null.</summary>
    Task<string?> GetAsync(string key, CancellationToken cancellationToken);

    /// <summary>Keeps a value under the key.</summary>
    Task PutAsync(string key, string value, CancellationToken cancellationToken);
}

/// <summary>An extraction to run (L06, section 1): a template over content.</summary>
/// <param name="Template">The extraction template's reference.</param>
/// <param name="Sources">The content, in order: a document's chunks, or a batch of messages.</param>
public sealed record ExtractionRequest(string Template, IReadOnlyList<ExtractionSource> Sources)
{
    /// <summary>The document's name, given to the model as data.</summary>
    public string? DocumentName { get; init; }

    /// <summary>The document's known metadata, given to the model as data.</summary>
    public IReadOnlyDictionary<string, JsonElement>? DocumentMetadata { get; init; }

    /// <summary>The resource the model use is recorded under, such as the document's id.</summary>
    public string? ResourceId { get; init; }

    /// <summary>An output schema made for this request, such as <c>builtin/metadata-fields</c>'s from a dataset's field definitions.</summary>
    public JsonObject? Schema { get; init; }

    /// <summary>Where results are kept; none keeps nothing.</summary>
    public IExtractionCache? Cache { get; init; }

    /// <summary>The run's start time, which relative dates resolve against.</summary>
    public DateTimeOffset Now { get; init; }

    /// <summary>The content's language, when known.</summary>
    public string? Language { get; init; }

    /// <summary>The values of the skill's placeholders, such as <c>{{ type }}</c>, written into its instructions (L06, section 5.3).</summary>
    public IReadOnlyDictionary<string, string>? Placeholders { get; init; }

    /// <summary>The model to run it on in place of the template's, such as a memory's own chat model.</summary>
    public string? Model { get; init; }

    /// <summary>The template already resolved, such as an unsaved document a test runs; <see cref="Template"/> is then its name.</summary>
    public ResolvedTemplate? Resolved { get; init; }

    /// <summary>The run the model use is recorded under, such as a test's <c>template-test:…</c>.</summary>
    public string? RunId { get; init; }

    /// <summary>Whether to keep the prompts the model is given, for a test's editors.</summary>
    public bool KeepPrompts { get; init; }

    /// <summary>An ontology to classify by in place of the template's, such as a graph compiler's <c>ontology</c> option.</summary>
    public string? Ontology { get; init; }
}

/// <summary>An item an extraction gives, with the sources it came from.</summary>
/// <param name="Value">The item.</param>
/// <param name="Sources">The identifiers of the sources it came from.</param>
public sealed record ExtractionItem(JsonNode Value, IReadOnlyList<string> Sources);

/// <summary>Something an extraction met that did not stop it.</summary>
/// <param name="Code">Its code, such as <c>extract.dropped</c>.</param>
/// <param name="Message">What happened.</param>
public sealed record ExtractionWarning(string Code, string Message);

/// <summary>What an extraction gave (L06, section 1).</summary>
/// <param name="Template">The template's name.</param>
/// <param name="Identity">The template version's identity.</param>
/// <param name="Target">Its output target: <c>metadata</c>, <c>record</c>, <c>graph</c>, <c>claims</c>, <c>memory</c>, <c>artifact:&lt;kind&gt;</c>.</param>
/// <param name="Scope">Its scope.</param>
/// <param name="Items">The items, to write through the target.</param>
/// <param name="Warnings">What it met.</param>
public sealed record ExtractionOutcome(string Template, string Identity, string Target, string Scope, IReadOnlyList<ExtractionItem> Items, IReadOnlyList<ExtractionWarning> Warnings)
{
    /// <summary>The record kind, for the target <c>record</c>.</summary>
    public string? Kind { get; init; }

    /// <summary>How many model calls it made.</summary>
    public int ModelCalls { get; init; }

    /// <summary>How many units came from the cache.</summary>
    public int CachedUnits { get; init; }

    /// <summary>How many units were dropped as invalid.</summary>
    public int DroppedUnits { get; init; }

    /// <summary>The tokens the model read.</summary>
    public long InputTokens { get; init; }

    /// <summary>The tokens the model wrote.</summary>
    public long OutputTokens { get; init; }

    /// <summary>How many times the model named a function the template does not list.</summary>
    public int RefusedCalls { get; init; }

    /// <summary>The prompts the model was given, each as its messages, when the request kept them.</summary>
    public IReadOnlyList<string> Prompts { get; init; } = [];

    /// <summary>The entities and relations whose type the ontology mapped from an alias or to its other type (<c>ontology.mapped</c>).</summary>
    public int OntologyMapped { get; init; }

    /// <summary>The entities and relations the ontology did not allow (<c>ontology.dropped</c>).</summary>
    public int OntologyDropped { get; init; }
}

/// <summary>The error codes of extraction.</summary>
public static class ExtractionErrorCodes
{
    /// <summary>The extraction failed: <c>onInvalid: fail</c>, or a required template's unit dropped.</summary>
    public const string Failed = "extraction.failed";
}

/// <summary>
/// Runs an extraction template over content (L06, section 1): the one implementation that the extract stage, compilers,
/// memory and trying a template all call. It returns items; each caller writes them through its target.
/// </summary>
public interface IExtractionService
{
    /// <summary>Runs the extraction.</summary>
    /// <param name="request">What to extract from.</param>
    /// <param name="cancellationToken">Cancels it.</param>
    Task<Result<ExtractionOutcome>> ExtractAsync(ExtractionRequest request, CancellationToken cancellationToken);
}
