using System.Text.RegularExpressions;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.AI.Evaluation;

namespace PrismRag.Evaluation;

/// <summary>Decides whether a passage supports a statement: the judge of groundedness and citation precision.</summary>
public interface IStatementJudge
{
    /// <summary>The judge's name, which the report records.</summary>
    string Name { get; }

    /// <summary>Whether the passage supports the statement.</summary>
    Task<bool> SupportsAsync(string statement, string passage, CancellationToken cancellationToken);
}

/// <summary>
/// The offline judge: a passage supports a statement that it holds at least <see cref="Threshold"/> of the content
/// words of (its numbers and its words of three letters or more, other than common ones). It needs no model, so that an
/// evaluation runs anywhere and gives the same scores every time; it measures overlap, not meaning, which the model judge
/// of a Live run does.
/// </summary>
public sealed class LexicalJudge : IStatementJudge
{
    /// <summary>The share of a statement's content words a passage must hold.</summary>
    public const double Threshold = 0.6;

    private static readonly HashSet<string> _common = new(StringComparer.OrdinalIgnoreCase)
    {
        "the", "and", "for", "are", "was", "were", "with", "that", "this", "from", "have", "has", "had", "you", "your",
        "its", "into", "can", "will", "not", "but", "all", "any", "per", "each", "which", "when", "what", "how", "who",
        "they", "their", "there", "been", "also", "than", "then", "them", "our", "out", "about", "does", "did", "should",
    };

    /// <inheritdoc />
    public string Name => "lexical";

    /// <summary>The content words of a text.</summary>
    public static IReadOnlyList<string> ContentWords(string text) =>
        [.. Words.Of(text).Where(word => (word.Length >= 3 || word.All(char.IsDigit)) && !_common.Contains(word))];

    /// <inheritdoc />
    public Task<bool> SupportsAsync(string statement, string passage, CancellationToken cancellationToken)
    {
        var words = ContentWords(statement);
        if (words.Count == 0)
        {
            return Task.FromResult(true);
        }

        var held = Words.Of(passage).ToHashSet(StringComparer.Ordinal);
        return Task.FromResult((double)words.Count(held.Contains) / words.Count >= Threshold);
    }
}

/// <summary>The judge of a Live run: a chat model asked whether the passage supports the statement, answering yes or no.</summary>
/// <param name="client">The judge model; replayed from a cassette when the run replays one.</param>
public sealed class ModelJudge(IChatClient client) : IStatementJudge
{
    /// <summary>The judge's instruction.</summary>
    public const string Instruction = "You check answers against their sources. Decide whether the passage supports the statement: every fact in the statement must be stated in, or follow directly from, the passage. Answer with one word: yes or no.";

    /// <inheritdoc />
    public string Name => "model";

    /// <inheritdoc />
    public async Task<bool> SupportsAsync(string statement, string passage, CancellationToken cancellationToken)
    {
        var response = await client.GetResponseAsync(
            [new ChatMessage(ChatRole.System, Instruction), new ChatMessage(ChatRole.User, $"Passage:\n{passage}\n\nStatement:\n{statement}")],
            new ChatOptions { Temperature = 0, MaxOutputTokens = 4 },
            cancellationToken).ConfigureAwait(false);
        return response.Text.TrimStart().StartsWith("yes", StringComparison.OrdinalIgnoreCase);
    }
}

/// <summary>A cited span of an answer and the passages of its sources.</summary>
/// <param name="Start">The offset of its first character in the answer.</param>
/// <param name="End">The offset after its last character.</param>
/// <param name="Passages">The passages it cites.</param>
public sealed record Citation(int Start, int End, IReadOnlyList<string> Passages);

/// <summary>The passages the model was given for an answer.</summary>
public sealed class SuppliedPassagesContext(IReadOnlyList<string> passages) : EvaluationContext(ContextName, [.. passages.Select(passage => new TextContent(passage))])
{
    public const string ContextName = "Supplied passages";

    public IReadOnlyList<string> Passages { get; } = passages;
}

/// <summary>The citations of an answer.</summary>
public sealed class CitationsContext(IReadOnlyList<Citation> citations) : EvaluationContext(ContextName, $"{citations.Count} citation(s)")
{
    public const string ContextName = "Citations";

    public IReadOnlyList<Citation> Citations { get; } = citations;
}

/// <summary>A sentence of a text and where it is.</summary>
/// <param name="Text">The sentence.</param>
/// <param name="Start">The offset of its first character.</param>
/// <param name="End">The offset after its last character.</param>
public sealed record Sentence(string Text, int Start, int End);

/// <summary>The sentences of an answer, with their offsets.</summary>
public static partial class Sentences
{
    /// <summary>The sentences: text up to a full stop, question or exclamation mark before a space or the end, or a line.</summary>
    public static IReadOnlyList<Sentence> Of(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return [.. Boundary().Matches(text).Where(match => match.Value.Trim().Length > 0).Select(match => new Sentence(match.Value.Trim(), match.Index, match.Index + match.Length))];
    }

    [GeneratedRegex(@"[^\n]+?(?:[.!?]+(?=\s|$)|(?=\n)|$)", RegexOptions.Multiline)]
    private static partial Regex Boundary();
}

/// <summary>
/// The answer metrics of design 10 §7.2 as evaluators of <c>Microsoft.Extensions.AI.Evaluation</c>: each reads the
/// answer from the model's response and what it needs from the evaluation contexts, and asks the judge about statements.
/// </summary>
public static class AnswerMetrics
{
    public const string Groundedness = "Groundedness";
    public const string CitationPrecision = "Citation precision";
    public const string CitationCoverage = "Citation coverage";
    public const string Unanswerable = "Unanswerable handling";

    /// <summary>The fewest content words a sentence states a fact with, for citation coverage.</summary>
    public const int FactualWords = 3;

    /// <summary>What an answer that declines says, besides the assistant's empty response.</summary>
    public static IReadOnlyList<string> DeclineMarkers { get; } =
    [
        "do not hold", "does not hold", "no passage", "cannot find", "can't find", "could not find", "not in the documents",
        "don't know", "do not know", "no information",
    ];

    internal static T? Context<T>(IEnumerable<EvaluationContext>? contexts)
        where T : EvaluationContext => contexts?.OfType<T>().FirstOrDefault();

    internal static EvaluationResult Result(string name, double? value, string reason) =>
        new(new NumericMetric(name, value, reason));
}

/// <summary>Groundedness: the share of the answer's sentences that a supplied passage supports (NFR-QUAL-003).</summary>
public sealed class GroundednessEvaluator(IStatementJudge judge) : IEvaluator
{
    public IReadOnlyCollection<string> EvaluationMetricNames { get; } = [AnswerMetrics.Groundedness];

    public async ValueTask<EvaluationResult> EvaluateAsync(IEnumerable<ChatMessage> messages, ChatResponse modelResponse, ChatConfiguration? chatConfiguration = null, IEnumerable<EvaluationContext>? additionalContext = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modelResponse);
        var passages = AnswerMetrics.Context<SuppliedPassagesContext>(additionalContext)?.Passages ?? [];
        var sentences = Sentences.Of(modelResponse.Text);
        if (sentences.Count == 0)
        {
            return AnswerMetrics.Result(AnswerMetrics.Groundedness, 0, "The answer is empty.");
        }

        var supported = 0;
        foreach (var sentence in sentences)
        {
            foreach (var passage in passages)
            {
                if (await judge.SupportsAsync(sentence.Text, passage, cancellationToken).ConfigureAwait(false))
                {
                    supported++;
                    break;
                }
            }
        }

        return AnswerMetrics.Result(AnswerMetrics.Groundedness, (double)supported / sentences.Count, $"{supported} of {sentences.Count} sentence(s) supported by a supplied passage.");
    }
}

/// <summary>Citation precision: the share of citations whose passage supports the sentence it is cited for (NFR-QUAL-004).</summary>
public sealed class CitationPrecisionEvaluator(IStatementJudge judge) : IEvaluator
{
    public IReadOnlyCollection<string> EvaluationMetricNames { get; } = [AnswerMetrics.CitationPrecision];

    public async ValueTask<EvaluationResult> EvaluateAsync(IEnumerable<ChatMessage> messages, ChatResponse modelResponse, ChatConfiguration? chatConfiguration = null, IEnumerable<EvaluationContext>? additionalContext = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modelResponse);
        var text = modelResponse.Text;
        var citations = AnswerMetrics.Context<CitationsContext>(additionalContext)?.Citations ?? [];
        var pairs = 0;
        var supported = 0;
        foreach (var citation in citations)
        {
            var span = text[Math.Clamp(citation.Start, 0, text.Length)..Math.Clamp(citation.End, 0, text.Length)];
            foreach (var passage in citation.Passages)
            {
                pairs++;
                supported += await judge.SupportsAsync(span, passage, cancellationToken).ConfigureAwait(false) ? 1 : 0;
            }
        }

        return pairs == 0
            ? AnswerMetrics.Result(AnswerMetrics.CitationPrecision, null, "The answer cites nothing.")
            : AnswerMetrics.Result(AnswerMetrics.CitationPrecision, (double)supported / pairs, $"{supported} of {pairs} citation(s) supported by their source.");
    }
}

/// <summary>Citation coverage: the share of factual sentences that carry a citation (NFR-QUAL-005).</summary>
public sealed class CitationCoverageEvaluator : IEvaluator
{
    public IReadOnlyCollection<string> EvaluationMetricNames { get; } = [AnswerMetrics.CitationCoverage];

    public ValueTask<EvaluationResult> EvaluateAsync(IEnumerable<ChatMessage> messages, ChatResponse modelResponse, ChatConfiguration? chatConfiguration = null, IEnumerable<EvaluationContext>? additionalContext = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modelResponse);
        var citations = AnswerMetrics.Context<CitationsContext>(additionalContext)?.Citations ?? [];
        var factual = Sentences.Of(modelResponse.Text).Where(sentence => LexicalJudge.ContentWords(sentence.Text).Count >= AnswerMetrics.FactualWords).ToList();
        if (factual.Count == 0)
        {
            return ValueTask.FromResult(AnswerMetrics.Result(AnswerMetrics.CitationCoverage, null, "The answer states no fact."));
        }

        var covered = factual.Count(sentence => citations.Any(citation => citation.Start < sentence.End && citation.End > sentence.Start));
        return ValueTask.FromResult(AnswerMetrics.Result(AnswerMetrics.CitationCoverage, (double)covered / factual.Count, $"{covered} of {factual.Count} factual sentence(s) cited."));
    }
}

/// <summary>Unanswerable handling: 1 when the answer declines, as it should when the corpus lacks the answer (NFR-QUAL-006).</summary>
/// <param name="emptyResponse">The assistant's fixed answer when retrieval finds nothing.</param>
public sealed class UnanswerableEvaluator(string emptyResponse) : IEvaluator
{
    public IReadOnlyCollection<string> EvaluationMetricNames { get; } = [AnswerMetrics.Unanswerable];

    /// <summary>Whether an answer declines.</summary>
    public bool Declines(string answer)
    {
        ArgumentNullException.ThrowIfNull(answer);
        return string.Equals(answer.Trim(), emptyResponse.Trim(), StringComparison.Ordinal)
            || AnswerMetrics.DeclineMarkers.Any(marker => answer.Contains(marker, StringComparison.OrdinalIgnoreCase));
    }

    public ValueTask<EvaluationResult> EvaluateAsync(IEnumerable<ChatMessage> messages, ChatResponse modelResponse, ChatConfiguration? chatConfiguration = null, IEnumerable<EvaluationContext>? additionalContext = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(modelResponse);
        var declined = Declines(modelResponse.Text);
        return ValueTask.FromResult(AnswerMetrics.Result(AnswerMetrics.Unanswerable, declined ? 1 : 0, declined ? "The answer declines." : "The answer answers a question the corpus does not."));
    }
}
