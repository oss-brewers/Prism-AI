using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.AI;
using PrismRag.Abstractions.Common;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Security;

namespace PrismRag.Abstractions.Models;

/// <summary>What a model provider plugin is and what its instances are configured with.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ModelProviderDescriptor
{
    /// <summary>The id of the provider, for example <c>openai</c>.</summary>
    public required string Id { get; init; }

    /// <summary>The name shown to administrators.</summary>
    public required string DisplayName { get; init; }

    /// <summary>Everything any model of the provider can do.</summary>
    public required ModelCapabilities Capabilities { get; init; }

    /// <summary>The schema of the settings of one instance. The web client renders the form from it.</summary>
    public JsonSchemaDocument SettingsSchema { get; init; } = JsonSchemaDocument.Empty;

    /// <summary>The regions an instance can be placed in, when the provider has regions.</summary>
    public IReadOnlyList<string> Regions { get; init; } = [];
}

/// <summary>
/// One configured account of a provider: where it is and how to reach it. Credentials are a reference to a
/// secret, never the secret.
/// </summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ProviderInstance
{
    /// <summary>The id of the instance.</summary>
    public required string Id { get; init; }

    /// <summary>The id of the provider it is an instance of.</summary>
    public required string ProviderId { get; init; }

    /// <summary>The endpoint, when it differs from the provider's default.</summary>
    public Uri? Endpoint { get; init; }

    /// <summary>The region, when the provider has regions.</summary>
    public string? Region { get; init; }

    /// <summary>The settings that are not secret, as the provider's schema describes them.</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = FrozenDictionary<string, string>.Empty;

    /// <summary>The reference to the credentials, when the provider needs any.</summary>
    public SecretRef? Credential { get; init; }
}

/// <summary>One model of a provider and what it can do.</summary>
/// <param name="Name">The name the provider knows the model by.</param>
/// <param name="Capabilities">What the model can do.</param>
/// <param name="ContextWindow">The most tokens it reads.</param>
/// <param name="MaxOutputTokens">The most tokens it writes.</param>
/// <param name="EmbeddingDimensions">The width of its vectors, for an embedding model.</param>
/// <param name="SelectableDimensions">The widths that can be asked for instead, when the model can shorten its vectors.</param>
/// <param name="TokenizerId">The tokenizer that counts its tokens.</param>
/// <param name="Extra">Anything else the provider reports.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record ModelDescriptor(
    string Name,
    ModelCapabilities Capabilities,
    int? ContextWindow = null,
    int? MaxOutputTokens = null,
    int? EmbeddingDimensions = null,
    IReadOnlyList<int>? SelectableDimensions = null,
    string? TokenizerId = null,
    IReadOnlyDictionary<string, string>? Extra = null);

/// <summary>Whether an instance could be reached with its settings.</summary>
/// <param name="Succeeded">True when the provider answered and accepted the credentials.</param>
/// <param name="Message">What went wrong, for an administrator.</param>
/// <param name="Latency">How long the provider took to answer.</param>
public sealed record ConnectionCheck(bool Succeeded, string? Message = null, TimeSpan? Latency = null)
{
    /// <summary>A check that passed.</summary>
    public static ConnectionCheck Success(TimeSpan? latency = null) => new(true, null, latency);

    /// <summary>A check that failed.</summary>
    public static ConnectionCheck Failure(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        return new ConnectionCheck(false, message);
    }
}

/// <summary>What is left on a provider account.</summary>
/// <param name="Amount">The amount.</param>
/// <param name="Currency">The ISO 4217 code of the currency, or the provider's name for its credits.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record AccountBalance(decimal Amount, string Currency);

/// <summary>
/// A model provider. It describes itself, checks a connection and lists models; what it can create it says
/// by implementing the matching factory interfaces. The platform, not the plugin, wraps every client a
/// factory returns with telemetry, metering, rate limiting and resilience.
/// </summary>
public interface IModelProviderPlugin
{
    /// <summary>What the provider is.</summary>
    ModelProviderDescriptor Descriptor { get; }

    /// <summary>Checks that an instance can be reached with its settings.</summary>
    Task<ConnectionCheck> CheckConnectionAsync(ProviderInstance instance, CancellationToken cancellationToken);

    /// <summary>Lists the models an instance offers.</summary>
    Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(ProviderInstance instance, CancellationToken cancellationToken);
}

/// <summary>Implemented by a provider that has chat models.</summary>
public interface IChatModelFactory
{
    /// <summary>Creates a chat client for a model.</summary>
    IChatClient CreateChatClient(ProviderInstance instance, ModelDescriptor model);
}

/// <summary>Implemented by a provider that has embedding models.</summary>
public interface IEmbeddingModelFactory
{
    /// <summary>Creates an embedding generator for a model.</summary>
    IEmbeddingGenerator<string, Embedding<float>> CreateEmbeddingGenerator(ProviderInstance instance, ModelDescriptor model);
}

/// <summary>Implemented by a provider that has rerank models.</summary>
public interface IRerankModelFactory
{
    /// <summary>Creates a reranker for a model.</summary>
    IReranker CreateReranker(ProviderInstance instance, ModelDescriptor model);
}

/// <summary>Implemented by a provider that has speech-to-text models.</summary>
public interface ISpeechToTextModelFactory
{
    /// <summary>Creates a transcriber for a model.</summary>
    ISpeechToText CreateSpeechToText(ProviderInstance instance, ModelDescriptor model);
}

/// <summary>Implemented by a provider that has text-to-speech models.</summary>
public interface ITextToSpeechModelFactory
{
    /// <summary>Creates a synthesiser for a model.</summary>
    ITextToSpeech CreateTextToSpeech(ProviderInstance instance, ModelDescriptor model);
}

/// <summary>Implemented by a provider that has document recognition models.</summary>
public interface IDocumentOcrModelFactory
{
    /// <summary>Creates a recogniser for a model.</summary>
    IDocumentOcr CreateDocumentOcr(ProviderInstance instance, ModelDescriptor model);
}

/// <summary>Implemented by a provider that can report what is left on an account.</summary>
public interface IAccountBalanceProvider
{
    /// <summary>The balance of an instance's account, or null when the provider does not say.</summary>
    Task<AccountBalance?> GetBalanceAsync(ProviderInstance instance, CancellationToken cancellationToken);
}

/// <summary>
/// Implemented by a provider that ships a catalogue of the models it knows (FR-MOD-006). The platform lists these when
/// the provider has no listing of its own, and fills in what a listing leaves out, such as the context window.
/// </summary>
public interface IModelPresets
{
    /// <summary>The models the provider knows, with what each can do.</summary>
    IReadOnlyList<ModelDescriptor> Presets { get; }
}

/// <summary>How relevant one document is to a query.</summary>
/// <param name="Index">The position of the document in the list that was passed in.</param>
/// <param name="Score">The relevance, from 0 to 1.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record RerankScore(int Index, double Score);

/// <summary>How a rerank call is made.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record RerankOptions
{
    /// <summary>Return only the best this many, or null for all.</summary>
    public int? TopN { get; init; }

    /// <summary>The most tokens of one document the model reads; the rest is cut off.</summary>
    public int? MaximumDocumentTokens { get; init; }
}

/// <summary>Scores documents against a query.</summary>
public interface IReranker
{
    /// <summary>Scores each document. The result holds one score for every document, or the best few when asked.</summary>
    Task<IReadOnlyList<RerankScore>> RerankAsync(
        string query,
        IReadOnlyList<string> documents,
        RerankOptions? options = null,
        CancellationToken cancellationToken = default);
}

/// <summary>How audio is transcribed.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record TranscriptionOptions
{
    /// <summary>The language spoken, when it is known.</summary>
    public string? Language { get; init; }

    /// <summary>The media type of the audio.</summary>
    public string? MediaType { get; init; }

    /// <summary>Words the model should expect, such as names.</summary>
    public string? Prompt { get; init; }
}

/// <summary>A part of a transcript with its time in the recording.</summary>
/// <param name="Start">Where it starts.</param>
/// <param name="End">Where it ends.</param>
/// <param name="Text">What was said.</param>
/// <param name="Speaker">Who said it, when the model tells speakers apart.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record TranscriptSegment(TimeSpan Start, TimeSpan End, string Text, string? Speaker = null);

/// <summary>What was said in a recording.</summary>
/// <param name="Text">The whole text.</param>
/// <param name="Language">The language the model heard.</param>
/// <param name="Duration">The length of the recording.</param>
/// <param name="Segments">The text in timed parts, when the model reports them.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record Transcript(string Text, string? Language = null, TimeSpan? Duration = null, IReadOnlyList<TranscriptSegment>? Segments = null);

/// <summary>Turns speech into text.</summary>
public interface ISpeechToText
{
    /// <summary>Transcribes a recording.</summary>
    Task<Transcript> TranscribeAsync(Stream audio, TranscriptionOptions? options = null, CancellationToken cancellationToken = default);
}

/// <summary>How speech is synthesised.</summary>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record SpeechOptions
{
    /// <summary>The voice.</summary>
    public string? Voice { get; init; }

    /// <summary>The language.</summary>
    public string? Language { get; init; }

    /// <summary>The media type to produce, for example <c>audio/mpeg</c>.</summary>
    public string? MediaType { get; init; }

    /// <summary>The speed, where 1 is normal.</summary>
    public double Speed { get; init; } = 1.0;
}

/// <summary>A piece of synthesised audio.</summary>
/// <param name="Data">The bytes.</param>
/// <param name="MediaType">Their media type.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record AudioChunk(ReadOnlyMemory<byte> Data, string MediaType);

/// <summary>Turns text into speech.</summary>
public interface ITextToSpeech
{
    /// <summary>Synthesises speech and yields it as it is produced.</summary>
    IAsyncEnumerable<AudioChunk> SynthesizeAsync(string text, SpeechOptions? options = null, CancellationToken cancellationToken = default);
}

/// <summary>A page image or a document to recognise.</summary>
/// <param name="Content">The bytes.</param>
/// <param name="MediaType">Their media type.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record OcrRequest(Stream Content, string MediaType)
{
    /// <summary>The languages to expect.</summary>
    public IReadOnlyList<string> Languages { get; init; } = [];

    /// <summary>The index of the page, when the content is one page of a document.</summary>
    public int? PageIndex { get; init; }
}

/// <summary>A run of recognised text and where it is on the page.</summary>
/// <param name="Text">The text.</param>
/// <param name="Position">Where it is, when the model reports positions.</param>
/// <param name="Confidence">How sure the model is, from 0 to 1.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record OcrTextBlock(string Text, Position? Position = null, double? Confidence = null);

/// <summary>What was recognised.</summary>
/// <param name="Text">The whole text in reading order.</param>
/// <param name="Blocks">The text in positioned runs.</param>
[ExcludeFromCodeCoverage(Justification = "Data contract without behaviour.")]
public sealed record OcrResult(string Text, IReadOnlyList<OcrTextBlock> Blocks);

/// <summary>Recognises text in page images and documents.</summary>
public interface IDocumentOcr
{
    /// <summary>Recognises the text of a page image or a document.</summary>
    Task<OcrResult> RecognizeAsync(OcrRequest request, CancellationToken cancellationToken = default);
}

/// <summary>
/// Gives a model provider plugin the HTTP client of one of its instances (WP-2.8): the platform's resilience pipeline of
/// that instance (timeouts, retries that honour <c>Retry-After</c>, a circuit breaker, a concurrency limit) and the guard
/// against requests to private addresses. A plugin that has a factory uses it rather than making a client of its own.
/// </summary>
public interface IProviderHttpClientFactory
{
    /// <summary>
    /// A client for the instance. A handler of the plugin's own, such as one that signs requests or reads the provider's
    /// error statuses, goes outermost, so that it sees each request once and each final answer after the retries.
    /// </summary>
    HttpClient CreateClient(ProviderInstance instance, DelegatingHandler? outermost = null);
}
