using PrismRag.Abstractions.Retrieval;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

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

    /// <summary>What the request changes of the settings; with a template, only to make the answer smaller (C5.2).</summary>
    public AnswerOverrides? Overrides { get; init; }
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

    /// <summary>
    /// How the answer carries its citations (L10, section 4): <c>structured</c> as spans beside a text without markers,
    /// <c>inline</c> as <c>[n]</c> markers at the spans' ends as well, or <c>none</c>.
    /// </summary>
    public string CitationMode { get; init; } = AnswerCitationModes.Structured;

    /// <summary>
    /// The answer check (L08, section 9): <c>off</c>, <c>on</c> (a sentence graded unsupported is regenerated once, then
    /// removed), or <c>strict</c> (one graded partly supported as well).
    /// </summary>
    public string Check { get; init; } = "off";
}

/// <summary>The ways an answer carries its citations.</summary>
public static class AnswerCitationModes
{
    /// <summary>Spans beside a text without markers.</summary>
    public const string Structured = "structured";

    /// <summary>Spans, and <c>[n]</c> markers at their ends in the text.</summary>
    public const string Inline = "inline";

    /// <summary>No citations.</summary>
    public const string None = "none";

    /// <summary>Every mode.</summary>
    public static IReadOnlyList<string> All { get; } = [Structured, Inline, None];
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
public sealed record AnswerRetrievalCompleted(int Found, int Included) : AnswerEvent
{
    /// <summary>The strategy that retrieved.</summary>
    public string Strategy { get; init; } = "hybrid";

    /// <summary>Whether the strategy finished its work.</summary>
    public Completeness Completeness { get; init; } = Completeness.Complete;

    /// <summary>Who the retrieval was answered for.</summary>
    public RetrievalIdentity? Identity { get; init; }

    /// <summary>The sources given to the model, by the number the answer cites them under.</summary>
    public IReadOnlyList<SourceRef> Sources { get; init; } = [];
}

/// <summary>A piece of the model's reasoning, for a model that gives it.</summary>
/// <param name="Text">The piece.</param>
public sealed record AnswerReasoningDelta(string Text) : AnswerEvent;

/// <summary>A piece of the answer's text. Markers are never in it: they are attributed at the end.</summary>
/// <param name="Text">The piece.</param>
public sealed record AnswerContentDelta(string Text) : AnswerEvent;

/// <summary>The answer's citations: which spans rest on which sources.</summary>
/// <param name="Answer">The cited answer.</param>
public sealed record AnswerCitations(CitedAnswer Answer) : AnswerEvent;

/// <summary>A sentence the answer check removed, with why.</summary>
/// <param name="Text">The sentence.</param>
/// <param name="Reason">Why: <c>unsupported</c> or <c>partly supported</c>.</param>
public sealed record UnsupportedSentence(string Text, string Reason);

/// <summary>The answer check revised the answer: a client that showed the stream replaces what it showed.</summary>
/// <param name="Text">The revised answer.</param>
/// <param name="Citations">Its citations.</param>
/// <param name="Removed">The sentences removed.</param>
public sealed record AnswerRevised(string Text, IReadOnlyList<CitationSpan> Citations, IReadOnlyList<UnsupportedSentence> Removed) : AnswerEvent;

/// <summary>The tokens the model read and wrote.</summary>
/// <param name="InputTokens">Read.</param>
/// <param name="OutputTokens">Written.</param>
public sealed record AnswerUsage(long InputTokens, long OutputTokens) : AnswerEvent;

/// <summary>The answer ended.</summary>
/// <param name="Text">The whole answer, without markers.</param>
/// <param name="FinishReason">Why the model stopped: <c>stop</c>, <c>length</c>, or <c>empty</c> for the empty response.</param>
public sealed record AnswerCompleted(string Text, string FinishReason) : AnswerEvent
{
    /// <summary>The answer's citations.</summary>
    public IReadOnlyList<CitationSpan> Citations { get; init; } = [];

    /// <summary>Its sources.</summary>
    public IReadOnlyList<SourceRef> Sources { get; init; } = [];

    /// <summary>Whether the retrieval it rests on was complete.</summary>
    public Completeness Completeness { get; init; } = Completeness.Complete;

    /// <summary>The sentences the answer check removed.</summary>
    public IReadOnlyList<UnsupportedSentence> Unsupported { get; init; } = [];
}

/// <summary>The answer failed; nothing of it stands.</summary>
/// <param name="Error">Why, with the model layer's code unchanged.</param>
public sealed record AnswerFailed(Error Error) : AnswerEvent;

/// <summary>What a request may change of an answer's settings (L10, section 4); with a template, only to make it smaller.</summary>
public sealed record AnswerOverrides
{
    /// <summary>The model target; without a template only.</summary>
    public string? Model { get; init; }

    /// <summary>The instructions; without a template only.</summary>
    public string? Instructions { get; init; }

    /// <summary>The most tokens the answer may take; with a template, at most the template's.</summary>
    public int? MaxOutputTokens { get; init; }

    /// <summary>How the answer carries its citations: <c>structured</c>, <c>inline</c> or <c>none</c>.</summary>
    public string? Citations { get; init; }

    /// <summary>The answer when nothing is found.</summary>
    public string? EmptyResponse { get; init; }

    /// <summary>The turns of history given to the model; with a template, at most the template's.</summary>
    public int? HistoryTurns { get; init; }
}

/// <summary>A request of <c>POST /answers</c> (L10, section 4).</summary>
/// <param name="Question">The question.</param>
public sealed record AnswerHttpRequest(string Question)
{
    /// <summary>A retrieval template, whose <c>answer</c> section gives the answer's settings.</summary>
    public string? Template { get; init; }

    /// <summary>The datasets to search; the template's when it names them.</summary>
    public IReadOnlyList<DatasetId> Datasets { get; init; } = [];

    /// <summary>The documents to restrict the search to.</summary>
    public IReadOnlyList<DocumentId>? Documents { get; init; }

    /// <summary>The conversation before the question, oldest first.</summary>
    public IReadOnlyList<RetrievalTurn>? History { get; init; }

    /// <summary>The retrieval's settings, which only narrow a template's.</summary>
    public RetrievalSettings? Settings { get; init; }

    /// <summary>The strategy, without a template.</summary>
    public string? Strategy { get; init; }

    /// <summary>The answer's overrides.</summary>
    public AnswerOverrides? Answer { get; init; }

    /// <summary>Whether the answer is streamed as server-sent events; one response when false.</summary>
    public bool Stream { get; init; } = true;
}

/// <summary>The response of <c>POST /answers</c> with <c>stream: false</c>: the completed answer, with its usage beside it.</summary>
/// <param name="Text">The answer.</param>
/// <param name="Citations">Its citations.</param>
/// <param name="Sources">Its sources.</param>
/// <param name="Completeness">Whether the retrieval was complete.</param>
/// <param name="FinishReason">Why the model stopped.</param>
/// <param name="Usage">The tokens read and written.</param>
public sealed record AnswerResponse(string Text, IReadOnlyList<CitationSpan> Citations, IReadOnlyList<SourceRef> Sources, Completeness Completeness, string FinishReason, AnswerUsage? Usage)
{
    /// <summary>The strategy that retrieved.</summary>
    public string Strategy { get; init; } = "hybrid";

    /// <summary>The model's reasoning, when it gave any.</summary>
    public string? Reasoning { get; init; }

    /// <summary>The sentences the answer check removed.</summary>
    public IReadOnlyList<UnsupportedSentence> Unsupported { get; init; } = [];
}

/// <summary>A source of <c>POST /citations:attribute</c>: a passage handle, or text the caller obtained elsewhere.</summary>
/// <param name="Id">The number the text cites it under.</param>
public sealed record AttributionSource(int Id)
{
    /// <summary>A passage handle that retrieval gave.</summary>
    public string? Ref { get; init; }

    /// <summary>Text in place of a handle, marked <c>supplied</c>.</summary>
    public string? Text { get; init; }
}

/// <summary>A request of <c>POST /citations:attribute</c> (L08, section 9).</summary>
/// <param name="Text">The text with its <c>[ID:n]</c> markers.</param>
/// <param name="Sources">Its sources.</param>
public sealed record AttributionRequest(string Text, IReadOnlyList<AttributionSource> Sources)
{
    /// <summary>Whether a sentence left without a marker is attributed by similarity.</summary>
    public bool Attribute { get; init; } = true;
}
