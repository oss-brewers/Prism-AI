using PrismRag.SharedKernel;
using PrismRag.Abstractions.Retrieval;

namespace PrismRag.Retrieval.Contracts;

/// <summary>
/// A cited answer to a question, from retrieval and one model call (L01, section 4.2; L08, section 8; C1.5). Prism-RAG
/// stores nothing of an answer: no conversation, no message.
/// </summary>
public interface IAnswerService
{
    /// <summary>The events of an answer, in order: retrieval, the content as it is written, the citations, the usage, the end; or a failure.</summary>
    /// <param name="request">The question, its retrieval and the answer's settings.</param>
    /// <param name="cancellationToken">Cancels the answer.</param>
    IAsyncEnumerable<AnswerEvent> AnswerAsync(AnswerRequest request, CancellationToken cancellationToken);
}

/// <summary>A request for an answer.</summary>
/// <param name="Retrieval">The retrieval the answer is written from.</param>
public sealed record AnswerRequest(RetrievalRequest Retrieval)
{
    /// <summary>The answer's settings; null for the defaults (a retrieval template's <c>answer</c> section, from C5.2).</summary>
    public AnswerSettings? Settings { get; init; }

    /// <summary>Whether the content is streamed as it is written, or given whole at the end.</summary>
    public bool Stream { get; init; } = true;
}

/// <summary>How an answer is written (L04, section 1.4, <c>answer</c>).</summary>
public sealed record AnswerSettings
{
    /// <summary>The model target; null for the feature's default.</summary>
    public string? Model { get; init; }

    /// <summary>Instructions placed before the sources; null for the product's.</summary>
    public string? Instructions { get; init; }

    /// <summary>The most tokens the answer may take; never more than half the model's window.</summary>
    public int MaxOutputTokens { get; init; } = 1024;

    /// <summary>Whether the model is asked to cite with markers, and the markers are attributed.</summary>
    public bool Citations { get; init; } = true;

    /// <summary>The answer when retrieval finds nothing; null to ask the model all the same.</summary>
    public string? EmptyResponse { get; init; }

    /// <summary>The turns of history given to the model at most.</summary>
    public int HistoryTurns { get; init; } = 4;
}

/// <summary>An event of an answer. <see cref="Sequence"/> orders them.</summary>
public abstract record AnswerEvent
{
    /// <summary>The event's place in the answer, from 1.</summary>
    public required long Sequence { get; init; }
}

/// <summary>Retrieval finished: how many passages were found and how many fitted the model's window.</summary>
/// <param name="Found">The passages retrieval returned.</param>
/// <param name="Included">The passages given to the model.</param>
public sealed record AnswerRetrievalCompleted(int Found, int Included) : AnswerEvent;

/// <summary>A piece of the answer's text. Markers are never in it: they are attributed at the end.</summary>
/// <param name="Text">The piece.</param>
public sealed record AnswerContentDelta(string Text) : AnswerEvent;

/// <summary>The answer's citations: which spans rest on which sources.</summary>
/// <param name="Answer">The cited answer.</param>
public sealed record AnswerCitations(CitedAnswer Answer) : AnswerEvent;

/// <summary>The tokens the model read and wrote.</summary>
/// <param name="InputTokens">Read.</param>
/// <param name="OutputTokens">Written.</param>
public sealed record AnswerUsage(long InputTokens, long OutputTokens) : AnswerEvent;

/// <summary>The answer ended.</summary>
/// <param name="Text">The whole answer, without markers.</param>
/// <param name="FinishReason">Why the model stopped: <c>stop</c>, <c>length</c>, or <c>empty</c> for the empty response.</param>
public sealed record AnswerCompleted(string Text, string FinishReason) : AnswerEvent;

/// <summary>The answer failed; nothing of it stands.</summary>
/// <param name="Error">Why, with the model layer's code unchanged.</param>
public sealed record AnswerFailed(Error Error) : AnswerEvent;
