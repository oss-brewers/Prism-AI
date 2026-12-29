using Microsoft.Extensions.AI;
using PrismRag.SharedKernel;

namespace PrismRag.Abstractions.Models;

/// <summary>
/// Gives the knowledge side a model client for a use (low-level design L01, section 5; work package C1.2). Every model
/// call of Prism-RAG goes through it, and it is implemented over Prism Gateway (C2.1). A call names its feature and lane in
/// a <see cref="ModelUse"/>, and its model as a target string: <c>route:&lt;name&gt;</c>, <c>default:&lt;kind&gt;</c>,
/// <c>connection/model</c>, the platform's stored three-part reference <c>model@instance@provider</c> (read until the
/// baseline), or null for the feature's default.
/// </summary>
/// <remarks>The tenant is always the ambient one. A failure is thrown as a <see cref="ModelUnavailableException"/>.</remarks>
public interface IModelResolver
{
    /// <summary>A chat client for the use.</summary>
    /// <param name="use">The feature, lane and tags of the call.</param>
    /// <param name="target">The model target, or null for the feature's default.</param>
    /// <param name="cancellationToken">Cancels the resolution.</param>
    ValueTask<IChatClient> ChatAsync(ModelUse use, string? target, CancellationToken cancellationToken = default);

    /// <summary>An embedding generator for the use.</summary>
    /// <param name="use">The feature, lane and tags of the call.</param>
    /// <param name="target">The model target, or null for the feature's default.</param>
    /// <param name="cancellationToken">Cancels the resolution.</param>
    ValueTask<IEmbeddingGenerator<string, Embedding<float>>> EmbeddingAsync(ModelUse use, string? target, CancellationToken cancellationToken = default);

    /// <summary>A reranker for the use.</summary>
    /// <param name="use">The feature, lane and tags of the call.</param>
    /// <param name="target">The model target, or null for the feature's default.</param>
    /// <param name="cancellationToken">Cancels the resolution.</param>
    ValueTask<IReranker> RerankerAsync(ModelUse use, string? target, CancellationToken cancellationToken = default);

    /// <summary>
    /// What the model a target resolves to is: its resolved reference (which cache keys use, so that a route that changes
    /// its model does not serve the old model's results), its context window, its dimensions and its capabilities.
    /// </summary>
    /// <param name="target">The model target, or null for the kind's default.</param>
    /// <param name="kind">The kind of model asked for.</param>
    /// <param name="cancellationToken">Cancels the resolution.</param>
    ValueTask<ModelFacts> DescribeAsync(string? target, ModelKind kind, CancellationToken cancellationToken = default);
}

/// <summary>The kinds of model the knowledge side uses.</summary>
public enum ModelKind
{
    /// <summary>A chat (completion) model.</summary>
    Chat = 0,

    /// <summary>An embedding model.</summary>
    Embedding = 1,

    /// <summary>A reranking model.</summary>
    Rerank = 2,

    /// <summary>A model that grades passages (corrective retrieval), which is a chat model by another feature.</summary>
    Grader = 3,
}

/// <summary>What a resolved model is (L01, section 5).</summary>
/// <param name="Reference">The model as resolved: stable for a model, different for another, whatever route led to it.</param>
/// <param name="Kind">Its kind.</param>
/// <param name="Descriptor">Its descriptor: context window, maximum output, dimensions, tokenizer and capabilities.</param>
public sealed record ModelFacts(string Reference, ModelKind Kind, ModelDescriptor Descriptor)
{
    /// <summary>The tokens the model reads at most.</summary>
    public int? ContextWindow => Descriptor.ContextWindow;

    /// <summary>The dimensions of an embedding model's vectors.</summary>
    public int? Dimensions => Descriptor.EmbeddingDimensions;
}

/// <summary>A template's or a dataset's model targets, by kind (L01, section 5). Null is the feature's default.</summary>
/// <param name="Chat">The chat model's target.</param>
/// <param name="Embedding">The embedding model's target.</param>
/// <param name="Rerank">The reranking model's target.</param>
/// <param name="Grader">The grading model's target.</param>
public sealed record ModelTargets(string? Chat = null, string? Embedding = null, string? Rerank = null, string? Grader = null)
{
    /// <summary>No target set: every kind takes its feature's default.</summary>
    public static ModelTargets None { get; } = new();
}

/// <summary>What a model is used for, so that its use is routed, metered and limited against a feature and a resource.</summary>
/// <param name="Feature">The feature, from <see cref="ModelFeatures"/>, such as <c>ingestion.embed</c> or <c>retrieval.rerank</c>.</param>
/// <param name="ResourceId">The resource the use belongs to (a dataset, a document, a memory), if any.</param>
public sealed record ModelUse(string Feature, string? ResourceId = null)
{
    /// <summary>
    /// What the use needs beyond the kind of client asked for, such as <see cref="ModelCapabilities.Vision"/> for a chat
    /// with images. A model without it is refused.
    /// </summary>
    public ModelCapabilities Requires { get; init; }

    /// <summary>How the use waits for a rate limit: interactive fails fast, background waits its turn.</summary>
    public ModelLane Lane { get; init; }

    /// <summary>The run the use is part of (an ingestion run, a compilation), for tags.</summary>
    public string? RunId { get; init; }

    /// <summary>The caller's session, for tags.</summary>
    public string? SessionId { get; init; }

    /// <summary>The caller's subject, for tags.</summary>
    public string? UserId { get; init; }

    /// <summary>When the use must have finished, if it has a deadline.</summary>
    public DateTimeOffset? Deadline { get; init; }
}

/// <summary>How a model use waits when its provider is at its rate limit.</summary>
public enum ModelLane
{
    /// <summary>Someone is waiting for the answer: fail fast beyond a short wait, saying when to try again.</summary>
    Interactive = 0,

    /// <summary>Work in the background (ingestion, compilation): wait for the budget, behind interactive uses.</summary>
    Background = 1,
}

/// <summary>Thrown when a model cannot be resolved or used. Its error carries the model layer's code (Prism Gateway's from C2.1).</summary>
public sealed class ModelUnavailableException : Exception
{
    /// <summary>A failure that an error describes.</summary>
    /// <param name="error">Why the model is unavailable.</param>
    public ModelUnavailableException(Error error)
        : this(error, null)
    {
    }

    /// <summary>A failure that an error describes, with its cause.</summary>
    /// <param name="error">Why the model is unavailable.</param>
    /// <param name="innerException">The cause, if any.</param>
    public ModelUnavailableException(Error error, Exception? innerException)
        : base(error?.Message, innerException) => Error = error ?? throw new ArgumentNullException(nameof(error));

    /// <summary>A failure with no further detail.</summary>
    public ModelUnavailableException()
        : this(Error.Unexpected("model.unavailable", "The model is unavailable."))
    {
    }

    /// <summary>A failure with a message.</summary>
    /// <param name="message">What happened.</param>
    public ModelUnavailableException(string message)
        : this(Error.Unexpected("model.unavailable", message))
    {
    }

    /// <summary>A failure with a message and its cause.</summary>
    /// <param name="message">What happened.</param>
    /// <param name="innerException">The cause.</param>
    public ModelUnavailableException(string message, Exception innerException)
        : this(Error.Unexpected("model.unavailable", message), innerException)
    {
    }

    /// <summary>Why the model is unavailable.</summary>
    public Error Error { get; }

    /// <summary>The model layer's code.</summary>
    public string Code => Error.Code;
}

/// <summary>The codes of model errors the knowledge side gives (the model layer's own codes pass through unchanged).</summary>
public static class ModelErrorCodes
{
    /// <summary>A model target is not in a written form.</summary>
    public const string TargetInvalid = "model.reference_invalid";

    /// <summary>The model cannot do what the use needs.</summary>
    public const string CapabilityMissing = "model.capability_missing";

    /// <summary>No model is configured for the use.</summary>
    public const string NotConfigured = "model.not_configured";
}

/// <summary>
/// The written forms of a model target (L01, section 5): <c>route:&lt;name&gt;</c>, <c>default:&lt;kind&gt;</c>,
/// <c>connection/model</c>, and the platform's stored three-part reference <c>model@instance@provider</c>, which is read
/// until the baseline (C7.1) and translated by the gateway resolver (C2.1).
/// </summary>
public static class ModelTarget
{
    /// <summary>Whether a text is a model target in one of the written forms.</summary>
    /// <param name="text">The text.</param>
    public static bool IsValid(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length != text.Length || text.Length > 500)
        {
            return false;
        }

        if (text.StartsWith("route:", StringComparison.Ordinal))
        {
            return text.Length > "route:".Length;
        }

        if (text.StartsWith("default:", StringComparison.Ordinal))
        {
            return text["default:".Length..] is "chat" or "embedding" or "rerank" or "grader" or "vision" or "speech" or "ocr";
        }

        var at = text.Split('@');
        if (at.Length >= 3)
        {
            return at[^1].Length > 0 && at[^2].Length > 0 && string.Join('@', at[..^2]).Length > 0;
        }

        var slash = text.IndexOf('/', StringComparison.Ordinal);
        return slash > 0 && slash < text.Length - 1;
    }

    /// <summary>Whether a target is the platform's stored three-part reference.</summary>
    /// <param name="text">The target.</param>
    public static bool IsStoredReference(string? text) => IsValid(text) && !text!.StartsWith("route:", StringComparison.Ordinal) && !text.StartsWith("default:", StringComparison.Ordinal) && text.Split('@').Length >= 3;
}

/// <summary>
/// The models document parsing uses that are not chat, embedding or reranking: speech recognition and document
/// recognition. A stopgap of C1.2: C2.2 moves their factories into the parser plugins that use them.
/// </summary>
public interface IDocumentModels
{
    /// <summary>A transcriber for the use.</summary>
    /// <param name="use">The feature, lane and tags.</param>
    /// <param name="target">The model target, or null for the default.</param>
    /// <param name="cancellationToken">Cancels the resolution.</param>
    ValueTask<ISpeechToText> SpeechToTextAsync(ModelUse use, string? target, CancellationToken cancellationToken = default);

    /// <summary>A document recogniser for the use.</summary>
    /// <param name="use">The feature, lane and tags.</param>
    /// <param name="target">The model target, or null for the default.</param>
    /// <param name="cancellationToken">Cancels the resolution.</param>
    ValueTask<IDocumentOcr> DocumentOcrAsync(ModelUse use, string? target, CancellationToken cancellationToken = default);
}

/// <summary>
/// The features the knowledge side names when it calls a model (C1.2). A call site uses one of these, or a name built by
/// one of the methods below; a test over the sources holds that no other feature is used.
/// </summary>
public static class ModelFeatures
{
    /// <summary>Embedding chunks at ingestion.</summary>
    public const string IngestionEmbed = "ingestion.embed";

    /// <summary>Describing images and pages at parsing.</summary>
    public const string IngestionVision = "ingestion.vision";

    /// <summary>Rewriting a question with its history.</summary>
    public const string RetrievalRewrite = "retrieval.rewrite";

    /// <summary>Expanding a question with related terms or a hypothetical answer.</summary>
    public const string RetrievalExpand = "retrieval.expand";

    /// <summary>Inferring a metadata filter from a question.</summary>
    public const string RetrievalFilter = "retrieval.filter";

    /// <summary>Reranking candidates.</summary>
    public const string RetrievalRerank = "retrieval.rerank";

    /// <summary>Embedding a question.</summary>
    public const string RetrievalEmbed = "retrieval.embed";

    /// <summary>Answering a question over a table dataset in SQL.</summary>
    public const string RetrievalSql = "retrieval.sql";

    /// <summary>Inferring tags from a question.</summary>
    public const string RetrievalTags = "retrieval.tags";

    /// <summary>Attributing citations to an answer.</summary>
    public const string AnswersCite = "answers.cite";

    /// <summary>Generating an answer from passages.</summary>
    public const string AnswersGenerate = "answers.generate";

    /// <summary>The answer check: whether each sentence of an answer is supported by its sources (C5.3).</summary>
    public const string AnswersCheck = "answers.check";

    /// <summary>The grader of an evaluation run's answers (C5.9).</summary>
    public const string EvaluationGrade = "evaluation.grade";

    /// <summary>Extracting memory items from messages.</summary>
    public const string MemoryExtract = "memory.extract";

    /// <summary>Embedding memory items and queries.</summary>
    public const string MemoryEmbed = "memory.embed";

    /// <summary>Checking an embedding model's dimensions against a dataset's.</summary>
    public const string KnowledgeEmbeddingCheck = "knowledge.embedding_check";

    /// <summary>Transcribing audio at parsing.</summary>
    public const string IngestionTranscribe = "ingestion.transcribe";

    /// <summary>Recognising the text of scanned pages at parsing.</summary>
    public const string IngestionOcr = "ingestion.ocr";

    /// <summary>Embedding a compiled artifact.</summary>
    public const string CompilationEmbed = "compilation.embed";

    /// <summary>The feature of an enricher: <c>ingestion.enrich.&lt;enricher&gt;</c>.</summary>
    /// <param name="enricher">The enricher's id.</param>
    public static string Enrich(string enricher) => $"ingestion.enrich.{enricher}";

    /// <summary>The feature of an extraction by a template (L06, section 1.4).</summary>
    /// <param name="template">The extraction template's name.</param>
    public static string Extract(string template) => $"ingestion.extract.{template}";

    /// <summary>The feature of a compiler: <c>compilation.&lt;kind&gt;</c>.</summary>
    /// <param name="kind">The compiled artifact's kind.</param>
    public static string Compilation(string kind) => $"compilation.{kind}";

    /// <summary>The feature of a retrieval strategy's model calls (C5.1): <c>retrieval.strategy.&lt;strategy&gt;.&lt;step&gt;</c>, such as <c>retrieval.strategy.corrective.grade</c>.</summary>
    /// <param name="use">The strategy and its step, as <c>strategy.step</c>.</param>
    public static string Strategy(string use) => $"retrieval.strategy.{use}";

    /// <summary>Every fixed feature above.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        IngestionEmbed, IngestionVision, RetrievalRewrite, RetrievalExpand, RetrievalFilter, RetrievalRerank, RetrievalEmbed,
        RetrievalSql, RetrievalTags, AnswersCite, AnswersGenerate, AnswersCheck, MemoryExtract, MemoryEmbed, KnowledgeEmbeddingCheck,
        IngestionTranscribe, IngestionOcr, CompilationEmbed, EvaluationGrade,
    ];

    /// <summary>The prefixes of the features built by <see cref="Enrich"/> and <see cref="Compilation"/>.</summary>
    public static IReadOnlyList<string> Prefixes { get; } = ["ingestion.enrich.", "compilation.", "retrieval.strategy."];

    /// <summary>Whether a feature is one of the knowledge side's.</summary>
    /// <param name="feature">The feature.</param>
    public static bool IsKnown(string feature) =>
        All.Contains(feature, StringComparer.Ordinal) || Prefixes.Any(prefix => feature.StartsWith(prefix, StringComparison.Ordinal) && feature.Length > prefix.Length);
}

/// <summary>
/// Counts the tokens of text as a model's tokenizer does, so that a prompt is fitted to the model's context window before
/// it is sent. A counter that only estimates says so, and its caller keeps a wider margin.
/// </summary>
public interface ITokenCounter
{
    /// <summary>The tokenizer's name, such as <c>cl100k_base</c>, or <c>fallback</c> for the estimate.</summary>
    string Name { get; }

    /// <summary>True when the counts are an estimate rather than the model's own.</summary>
    bool IsApproximate { get; }

    /// <summary>The tokens of a text.</summary>
    /// <param name="text">The text.</param>
    int Count(string text);

    /// <summary>The tokens of a request's messages: their text, a few tokens for each message's framing, and the reply's priming.</summary>
    /// <param name="messages">The messages.</param>
    int Count(IEnumerable<ChatMessage> messages);

    /// <summary>The longest start of the text that holds no more than the given tokens. It never splits a character.</summary>
    /// <param name="text">The text.</param>
    /// <param name="maxTokens">The tokens it may hold.</param>
    string Truncate(string text, int maxTokens);

    /// <summary>
    /// The text cut into consecutive ranges of at most the given tokens each, which together cover it exactly. A single
    /// character that is itself more tokens than the limit makes a range of its own.
    /// </summary>
    /// <param name="text">The text.</param>
    /// <param name="maxTokens">The tokens a range may hold.</param>
    IReadOnlyList<Range> Split(string text, int maxTokens);
}

/// <summary>Chooses the token counter for a model, by its <see cref="ModelDescriptor.TokenizerId"/>.</summary>
public interface ITokenCounterProvider
{
    /// <summary>The model's counter, or the approximate fallback counter when its tokenizer is not known.</summary>
    /// <param name="model">The model.</param>
    ITokenCounter For(ModelDescriptor model);
}
