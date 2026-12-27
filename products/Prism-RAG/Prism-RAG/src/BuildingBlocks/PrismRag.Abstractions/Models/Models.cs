using System.Diagnostics.CodeAnalysis;
using PrismRag.Abstractions.Documents;

namespace PrismRag.Abstractions.Models;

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
