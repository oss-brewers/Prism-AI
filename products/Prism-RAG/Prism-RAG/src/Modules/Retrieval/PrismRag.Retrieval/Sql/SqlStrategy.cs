using System.Globalization;
using System.Text;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Pipeline;
using PrismRag.SharedKernel;

namespace PrismRag.Retrieval.Sql;

/// <summary>
/// <c>sql</c> (L08, section 6; C5.8): the platform's SQL answering behind the strategy port. A question over Table datasets
/// is translated into one checked <c>SELECT</c> over their rows (feature <c>retrieval.sql</c>) and run read-only; the result
/// is the first passage, as a table, followed by the rows it was computed from, which cite their documents. On any failure,
/// and where no dataset asked has rows, it runs <c>hybrid</c> and notes why. It is built into the module, as the SQL
/// service is the module's own.
/// </summary>
internal sealed class SqlStrategy : IRetrievalStrategy
{
    /// <summary>The strategy's identifier.</summary>
    public const string Id = "sql";

    public StrategyDescriptor Descriptor { get; } = new(Id, "SQL")
    {
        Description = "Translates a question over Table datasets into one checked SELECT over their rows, and answers from the result and the rows it rests on.",
        Requires = StrategyRequirements.RowProjection,
    };

    public async Task<Result<RetrievalResponse>> RetrieveAsync(StrategyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        var outcome = context.Services?.GetService(typeof(ISqlAnswerService)) is ISqlAnswerService sql
            ? await sql.AnswerAsync(context.Request.Request.Question, context.Request.Datasets, context.Request.Settings, cancellationToken).ConfigureAwait(false)
            : SqlOutcome.NotApplicable;
        if (outcome.Answer is not { } answer)
        {
            // Not a Table dataset, or SQL failed: ordinary retrieval, with the reason in the trace.
            var reason = outcome.Fallback ?? "No dataset asked has rows to query.";
            context.Trace.Add(new RetrievalTraceStep("sql", 2100, 0, 0, [$"sql: answered as hybrid. {reason}"]));
            var run = await context.Pipeline.RunAsync(new PipelineRequest(context.Request.Request.Question) { History = context.Request.Request.History ?? [] }, cancellationToken).ConfigureAwait(false);
            return run.IsFailure
                ? run.Error
                : HybridStrategy.ToResponse(run.Value) with { Completeness = outcome.Fallback is null ? Completeness.StoppedAt("requirements") : Completeness.Complete };
        }

        var table = new RankedChunk($"sql:{ContentHash.OfString(answer.Table.Statement).ToHex()[..16]}", "table", Markdown(answer.Table), null, default, "SQL result", answer.Dataset, [], null, null, [], new Dictionary<string, object?> { ["statement"] = answer.Table.Statement }, null, 1, 0, 0, 0)
        {
            Via = "sql",
        };
        context.Trace.Add(new RetrievalTraceStep("sql", 2100, 0, answer.Table.Rows.Count, [$"sql: {answer.Table.Statement}", $"{answer.Table.Rows.Count} rows, {answer.Rows.Count} cited"]));
        IReadOnlyList<RankedChunk> chunks = [table, .. answer.Rows];
        var documents = answer.Rows.Where(row => !row.Document.IsEmpty).GroupBy(row => row.Document)
            .Select(group => new DocumentAggregate(group.Key, group.First().DocumentName, group.First().Dataset, group.Count(), group.Max(row => row.Relevance)))
            .ToList();
        return new RetrievalResponse(chunks, documents, chunks.Count, new RetrievalTrace(context.Request.Request.Question, []));
    }

    /// <summary>A result as a Markdown table, for the answer's model and for a reader.</summary>
    public static string Markdown(SqlTable table)
    {
        ArgumentNullException.ThrowIfNull(table);
        static string Cell(string? value) => (value ?? "NULL").Replace("|", "\\|", StringComparison.Ordinal).Replace('\n', ' ');
        var text = new StringBuilder();
        text.Append("| ").Append(string.Join(" | ", table.Columns.Select(Cell))).Append(" |\n");
        text.Append('|').Append(string.Concat(table.Columns.Select(_ => "---|"))).Append('\n');
        foreach (var row in table.Rows)
        {
            text.Append("| ").Append(string.Join(" | ", row.Select(Cell))).Append(" |\n");
        }

        if (table.Rows.Count == 0)
        {
            text.Append(CultureInfo.InvariantCulture, $"(no rows)\n");
        }

        return text.ToString().TrimEnd();
    }
}
