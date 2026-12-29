using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Retrieval;
using PrismRag.Knowledge.Contracts;
using PrismRag.Retrieval.Contracts;
using PrismRag.Retrieval.Pipeline;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Retrieval.Sql;

/// <summary>
/// SQL question answering (FR-RET-040; design document 06, section 15). For the Table-template datasets among those
/// asked, the columns of their rows and a few sample values are described to the query model, which answers with the
/// dataset to read and one <c>SELECT</c> over the relation <c>rows</c>, and, for a result that does not keep the rows'
/// <c>_document</c> and <c>_row</c>, a second statement that selects the rows it was computed from. Each statement is
/// checked by <see cref="SqlStatementValidator"/> and run read-only with a five-second timeout and a cap of 200 rows,
/// under the workspace's row-level security. The rows read become numbered passages that cite their documents. A failed
/// translation, check or run gives the reason, and the caller answers by retrieval instead.
/// </summary>
internal sealed partial class SqlAnswerService(IDatasetCatalog datasets, IDatasetRowQueries rows, QueryModelCalls calls, ILogger<SqlAnswerService> logger) : ISqlAnswerService
{
    /// <summary>The template whose datasets are answered with SQL.</summary>
    public const string TableTemplate = "table";

    /// <summary>The step the translation is metered under, after <see cref="QueryModelCalls.FeaturePrefix"/>.</summary>
    public const string Step = "sql";

    /// <summary>The most rows a result holds.</summary>
    public const int MaximumRows = 200;

    /// <summary>The most rows cited for one answer.</summary>
    public const int MaximumCitedRows = 20;

    /// <summary>How long a statement may run.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    public async Task<SqlOutcome> AnswerAsync(string question, IReadOnlyList<DatasetId> requested, RetrievalSettings settings, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(question);
        ArgumentNullException.ThrowIfNull(requested);
        ArgumentNullException.ThrowIfNull(settings);
        if (requested.Count == 0 || string.IsNullOrWhiteSpace(question))
        {
            return SqlOutcome.NotApplicable;
        }

        var tables = (await datasets.ReadableAsync([.. requested.Distinct()], cancellationToken).ConfigureAwait(false))
            .Where(dataset => string.Equals(dataset.Template, TableTemplate, StringComparison.OrdinalIgnoreCase)).ToList();
        if (tables.Count == 0)
        {
            return SqlOutcome.NotApplicable;
        }

        var described = new List<(SearchableDataset Dataset, IReadOnlyList<RowColumn> Columns)>();
        foreach (var table in tables)
        {
            var columns = await rows.ColumnsAsync(table.Id, cancellationToken).ConfigureAwait(false);
            if (columns.Count > 0)
            {
                described.Add((table, columns));
            }
        }

        if (described.Count == 0)
        {
            return Fallback("The Table datasets have no rows yet.");
        }

        JsonElement? translated;
        try
        {
            translated = await calls.AskAsync(Step, settings, Prompt(question, described), cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (QueryModelCalls.IsSkippable(exception))
        {
            return Fallback($"The question could not be translated: {exception.Message}");
        }

        if (Translation(translated, described.Count) is not { } translation)
        {
            return Fallback("The model gave no statement for the question.");
        }

        var dataset = described[translation.Dataset].Dataset;
        var statement = SqlStatementValidator.Validate(translation.Sql, MaximumRows);
        if (!statement.IsValid)
        {
            return Fallback($"The statement was refused: {statement.Problem}");
        }

        var result = await rows.QueryAsync(dataset.Id, statement.Sql!, Timeout, cancellationToken).ConfigureAwait(false);
        if (result.IsFailure)
        {
            return Fallback(result.Error.Message);
        }

        var cited = result.Value;
        if (cited.Sources.All(source => source is null) && translation.Evidence is { } evidence
            && SqlStatementValidator.Validate(evidence, MaximumCitedRows) is { IsValid: true } evidenceStatement)
        {
            // The rows an aggregate was computed from; without them the answer stands, uncited.
            var found = await rows.QueryAsync(dataset.Id, evidenceStatement.Sql!, Timeout, cancellationToken).ConfigureAwait(false);
            if (found.IsSuccess)
            {
                cited = found.Value;
            }
        }

        var passages = await PassagesAsync(dataset, cited, cancellationToken).ConfigureAwait(false);
        LogAnswered(logger, dataset.Id.Value, result.Value.Rows.Count, passages.Count);
        return new SqlOutcome(new SqlAnswer(dataset.Id, new SqlTable(statement.Sql!, result.Value.Columns, result.Value.Rows), passages), null);
    }

    /// <summary>The prompt that asks for the statement: the question, and each dataset's columns with their types and sample values.</summary>
    public static string Prompt(string question, IReadOnlyList<(SearchableDataset Dataset, IReadOnlyList<RowColumn> Columns)> described)
    {
        ArgumentNullException.ThrowIfNull(described);
        var prompt = new StringBuilder();
        prompt.Append("Translate the question into one PostgreSQL SELECT statement over the relation rows.").Append('\n');
        prompt.Append("Read only the relation rows; it has the columns listed, besides _document and _row, which say where each row comes from.").Append('\n');
        prompt.Append("Quote a column name with double quotes. Use no comment, no semicolon and no other relation.").Append('\n');
        prompt.Append("When the result does not keep _document and _row (a count, a sum, a group), also give evidence: a SELECT of * from rows with the same conditions, which lists the rows the result is computed from.").Append('\n');
        prompt.Append("Answer with a JSON object: {\"dataset\": <the number of the dataset>, \"sql\": \"<the statement>\", \"evidence\": \"<the evidence statement, or null>\"}.").Append('\n');
        for (var index = 0; index < described.Count; index++)
        {
            var (dataset, columns) = described[index];
            prompt.Append('\n').Append(CultureInfo.InvariantCulture, $"Dataset {index + 1}: {dataset.Name}").Append('\n');
            foreach (var column in columns)
            {
                prompt.Append(CultureInfo.InvariantCulture, $"- \"{column.Name}\" {column.Type}");
                if (column.Samples.Count > 0)
                {
                    prompt.Append(" (for example ").Append(string.Join(", ", column.Samples.Select(sample => sample.Length > 60 ? sample[..60] : sample))).Append(')');
                }

                prompt.Append('\n');
            }
        }

        prompt.Append('\n').Append("Question: ").Append(question);
        return prompt.ToString();
    }

    /// <summary>The dataset (by its place in the prompt), the statement and the evidence statement the model answered; null when it gave no statement.</summary>
    public static (int Dataset, string Sql, string? Evidence)? Translation(JsonElement? answer, int datasets)
    {
        if (answer is not { ValueKind: JsonValueKind.Object } found || !found.TryGetProperty("sql", out var sql) || sql.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(sql.GetString()))
        {
            return null;
        }

        var dataset = found.TryGetProperty("dataset", out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetInt32(out var given) ? given - 1 : 0;
        if (dataset < 0 || dataset >= datasets)
        {
            return null;
        }

        var evidence = found.TryGetProperty("evidence", out var rows) && rows.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(rows.GetString()) ? rows.GetString() : null;
        return (dataset, sql.GetString()!, evidence);
    }

    /// <summary>A row of a result as a passage's text: each column with its value.</summary>
    public static string RowText(IReadOnlyList<string> columns, IReadOnlyList<string?> values)
    {
        ArgumentNullException.ThrowIfNull(columns);
        ArgumentNullException.ThrowIfNull(values);
        return string.Join("; ", columns.Select((column, index) => $"{column}: {(index < values.Count ? values[index] ?? "null" : "null")}"));
    }

    private static SqlOutcome Fallback(string reason) => new(null, reason);

    // The cited rows, at most twenty, as passages of their documents, numbered in the order of the result.
    private async Task<IReadOnlyList<RankedChunk>> PassagesAsync(SearchableDataset dataset, RowQueryResult result, CancellationToken cancellationToken)
    {
        var cited = result.Sources.Select((source, index) => (Source: source, Index: index)).Where(entry => entry.Source is not null).Take(MaximumCitedRows).ToList();
        if (cited.Count == 0)
        {
            return [];
        }

        var names = await datasets.DocumentNamesAsync([.. cited.Select(entry => entry.Source!.Document).Distinct()], cancellationToken).ConfigureAwait(false);
        return [.. cited.Select(entry => new RankedChunk(
            string.Create(CultureInfo.InvariantCulture, $"{entry.Source!.Document.Value:N}:row:{entry.Source.RowIndex}"),
            "row",
            RowText(result.Columns, result.Rows[entry.Index]),
            null,
            entry.Source.Document,
            names.GetValueOrDefault(entry.Source.Document) ?? string.Empty,
            dataset.Id,
            [],
            null,
            null,
            [string.Create(CultureInfo.InvariantCulture, $"Row {entry.Source.RowIndex + 1}")],
            null,
            null,
            1,
            0,
            0,
            0))];
    }

    [LoggerMessage(Level = LogLevel.Information, Message = "A question was answered over the rows of dataset {Dataset}: {Rows} rows, {Cited} cited.")]
    private static partial void LogAnswered(ILogger logger, Guid dataset, int rows, int cited);
}
