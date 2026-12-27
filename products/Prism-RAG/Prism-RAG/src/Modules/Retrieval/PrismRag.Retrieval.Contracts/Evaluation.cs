using PrismRag.SharedKernel.Ids;
using PrismRag.Abstractions.Retrieval;

namespace PrismRag.Retrieval.Contracts;

/// <summary>The codes of the errors of evaluation sets and saved queries.</summary>
public static class EvaluationErrors
{
    /// <summary>The evaluation set, its run or the saved query does not exist, or the caller cannot see it.</summary>
    public const string NotFound = "evaluation.not_found";

    /// <summary>A field is out of its range.</summary>
    public const string Invalid = "evaluation.invalid";
}

/// <summary>A question of an evaluation set with what retrieval should find for it (FR-RET-022).</summary>
/// <param name="Question">The question.</param>
/// <param name="Documents">The documents a relevant result comes from.</param>
/// <param name="Passages">The passages a relevant result holds: a result matches one when it holds at least half of its words.</param>
public sealed record EvaluationCase(string Question, IReadOnlyList<DocumentId>? Documents = null, IReadOnlyList<string>? Passages = null)
{
    /// <summary>The expected answer, for the answer measures (C5.9); an empty one marks a question the datasets cannot answer.</summary>
    public string? Answer { get; init; }

    /// <summary>Statements a good answer makes, for the answer measures (C5.9).</summary>
    public IReadOnlyList<string>? Statements { get; init; }
}

/// <summary>An evaluation set to create or replace.</summary>
/// <param name="Name">Its name, 1 to 200 characters.</param>
/// <param name="Cases">Its questions, 1 to 200, each with at least one expected document or passage.</param>
public sealed record EvaluationSetRequest(string Name, IReadOnlyList<EvaluationCase> Cases);

/// <summary>An evaluation set of a dataset.</summary>
public sealed record EvaluationSetDto(Guid Id, DatasetId Dataset, string Name, IReadOnlyList<EvaluationCase> Cases, int Runs, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt);

/// <summary>A run of an evaluation set.</summary>
/// <param name="Settings">The retrieval settings to run with; the defaults when left out.</param>
/// <param name="K">The depth the metrics are taken at, 1 to 50; 10 when left out.</param>
public sealed record EvaluationRunRequest(RetrievalSettings? Settings = null, int? K = null)
{
    /// <summary>The retrieval template the cases are retrieved and answered under (C5.9), whose strategy the run uses unless <see cref="Strategy"/> is given.</summary>
    public string? Template { get; init; }

    /// <summary>The strategy the cases are retrieved with (C5.9); the template's, or <c>hybrid</c>, when none.</summary>
    public string? Strategy { get; init; }

    /// <summary>Whether each case is also answered, and the answer measured (C5.9).</summary>
    public bool Answers { get; init; }
}

/// <summary>The answer measures of a run, each the mean over the cases it applies to, from 0 to 1; null where no case applies (C5.9).</summary>
/// <param name="Groundedness">The share of an answer's sentences its supplied passages support.</param>
/// <param name="CitationPrecision">The share of citations whose cited passages support the sentence they mark.</param>
/// <param name="CitationCoverage">The share of an answer's sentences that carry a citation.</param>
/// <param name="Unanswerable">For the cases with no answer to give, the share answered with the empty response or a refusal.</param>
/// <param name="Statements">For the cases with expected statements, the share of them the answer states.</param>
/// <param name="Grader">The grader the measures came from: the model's reference, or <c>lexical</c>.</param>
public sealed record AnswerMeasures(double? Groundedness, double? CitationPrecision, double? CitationCoverage, double? Unanswerable, double? Statements, string Grader);

/// <summary>What a run cost (C5.9).</summary>
/// <param name="Cases">The cases run.</param>
/// <param name="AnswerTokens">The tokens the answers' model calls reported, input and output.</param>
/// <param name="GraderTokens">The tokens the grader's calls reported.</param>
/// <param name="Milliseconds">How long the run took.</param>
public sealed record EvaluationCost(int Cases, long AnswerTokens, long GraderTokens, long Milliseconds);

/// <summary>The metrics of a run, the mean over its cases.</summary>
/// <param name="K">The depth they are taken at.</param>
/// <param name="Recall">Recall at <paramref name="K"/>: the share of what was expected that the first results hold.</param>
/// <param name="Mrr">The mean reciprocal rank of the first relevant result.</param>
/// <param name="Ndcg">The normalised discounted cumulative gain at <paramref name="K"/>.</param>
public sealed record EvaluationMetrics(int K, double Recall, double Mrr, double Ndcg);

/// <summary>What a run found for one case.</summary>
/// <param name="Case">The case's place in the set, from 0.</param>
/// <param name="Question">Its question.</param>
/// <param name="Rank">The rank of the first relevant result, from 1; null when none of the first results is.</param>
/// <param name="Recall">Its recall at the run's depth.</param>
/// <param name="ReciprocalRank">The reciprocal of <paramref name="Rank"/>; 0 without one.</param>
/// <param name="Ndcg">Its normalised discounted cumulative gain.</param>
/// <param name="Results">The chunks of the first results, best first.</param>
public sealed record EvaluationCaseResult(int Case, string Question, int? Rank, double Recall, double ReciprocalRank, double Ndcg, IReadOnlyList<string> Results)
{
    /// <summary>The case's answer, when the run answered (C5.9).</summary>
    public string? Answer { get; init; }

    /// <summary>The case's answer measures, when the run answered (C5.9): the same names as the run's, for this case alone.</summary>
    public AnswerMeasures? Measures { get; init; }

    /// <summary>The tokens the case's answer reported (C5.9).</summary>
    public long? Tokens { get; init; }
}

/// <summary>A run of an evaluation set: its settings, metrics and cases; runs are kept as the set's history.</summary>
public sealed record EvaluationRunDto(Guid Id, Guid Set, RetrievalSettings Settings, EvaluationMetrics Metrics, IReadOnlyList<EvaluationCaseResult> Cases, DateTimeOffset RanAt)
{
    /// <summary>The strategy the run retrieved with (C5.9).</summary>
    public string Strategy { get; init; } = "hybrid";

    /// <summary>The retrieval template the run named, if any (C5.9).</summary>
    public string? Template { get; init; }

    /// <summary>The answer measures, when the run answered (C5.9).</summary>
    public AnswerMeasures? Answers { get; init; }

    /// <summary>What the run cost (C5.9).</summary>
    public EvaluationCost? Cost { get; init; }
}

/// <summary>How one case ranked in two runs.</summary>
/// <param name="Case">The case's place in the set, from 0.</param>
/// <param name="Question">Its question.</param>
/// <param name="BaseRank">The rank of its first relevant result in the first run; null when it found none.</param>
/// <param name="OtherRank">The same in the other run.</param>
/// <param name="Delta">How many places the first relevant result rose in the other run (positive is better); null when either run found none.</param>
public sealed record CaseRankDelta(int Case, string Question, int? BaseRank, int? OtherRank, int? Delta);

/// <summary>Two runs of a set side by side, with each case's rank delta.</summary>
public sealed record EvaluationComparisonDto(Guid Base, Guid Other, EvaluationMetrics BaseMetrics, EvaluationMetrics OtherMetrics, IReadOnlyList<CaseRankDelta> Cases);

/// <summary>A test query to save with its settings (FR-RET-021).</summary>
/// <param name="Name">Its name, 1 to 200 characters.</param>
/// <param name="Question">The question.</param>
/// <param name="Settings">The settings; the defaults when left out.</param>
public sealed record SavedQueryRequest(string Name, string Question, RetrievalSettings? Settings = null);

/// <summary>A saved test query of a dataset.</summary>
public sealed record SavedQueryDto(Guid Id, DatasetId Dataset, string Name, string Question, RetrievalSettings Settings, DateTimeOffset CreatedAt);

/// <summary>One question retrieved with two settings, to compare them (FR-RET-021).</summary>
public sealed record RetrievalComparisonRequest(string Question, IReadOnlyList<DatasetId> Datasets, RetrievalSettings First, RetrievalSettings Second);

/// <summary>How a chunk ranked with each of two settings.</summary>
/// <param name="Chunk">The chunk.</param>
/// <param name="Text">Its text.</param>
/// <param name="DocumentName">Its document's name.</param>
/// <param name="FirstRank">Its rank with the first settings, from 1; null when they did not return it.</param>
/// <param name="SecondRank">The same with the second settings.</param>
/// <param name="Delta">How many places it rose with the second settings (positive is better); null when one of them did not return it.</param>
public sealed record ChunkRankChange(string Chunk, string Text, string DocumentName, int? FirstRank, int? SecondRank, int? Delta);

/// <summary>The chunks either settings returned, by their best rank.</summary>
public sealed record RetrievalComparisonDto(IReadOnlyList<ChunkRankChange> Chunks);
