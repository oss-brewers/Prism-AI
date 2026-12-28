using PrismRag.Abstractions.Retrieval;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Contracts;

/// <summary>The result of a statement over a Table-template dataset's rows.</summary>
/// <param name="Statement">The statement as it ran, its row limit injected.</param>
/// <param name="Columns">The result's columns.</param>
/// <param name="Rows">Its rows, each value as text; null for a null.</param>
public sealed record SqlTable(string Statement, IReadOnlyList<string> Columns, IReadOnlyList<IReadOnlyList<string?>> Rows);

/// <summary>A question answered over a Table-template dataset's rows (FR-RET-040; design document 06, section 15).</summary>
/// <param name="Dataset">The dataset whose rows were read.</param>
/// <param name="Table">The result.</param>
/// <param name="Rows">The rows the result was read from, as passages that cite their documents, numbered in that order.</param>
public sealed record SqlAnswer(DatasetId Dataset, SqlTable Table, IReadOnlyList<RankedChunk> Rows);

/// <summary>What SQL answering made of a question: an answer, or why retrieval answers it instead.</summary>
/// <param name="Answer">The answer; null when retrieval answers the question.</param>
/// <param name="Fallback">Why retrieval answers it, for the trace; null when SQL answering does not apply (no Table-template dataset) or answered.</param>
public sealed record SqlOutcome(SqlAnswer? Answer, string? Fallback)
{
    /// <summary>The outcome when no dataset asked is a Table-template one.</summary>
    public static SqlOutcome NotApplicable { get; } = new(null, null);
}

/// <summary>
/// SQL question answering (FR-RET-040; design document 06, section 15): for Table-template datasets, the question is
/// translated by a model into one <c>SELECT</c> over the dataset's rows, checked, and run read-only with a timeout and a
/// row cap, in the current workspace and as the current user; on any failure the caller falls back to retrieval.
/// </summary>
public interface ISqlAnswerService
{
    /// <summary>Answers the question over the rows of the Table-template datasets among those given, which the caller may read.</summary>
    Task<SqlOutcome> AnswerAsync(string question, IReadOnlyList<DatasetId> datasets, RetrievalSettings settings, CancellationToken cancellationToken);
}
