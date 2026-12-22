using System.Globalization;
using System.Text;
using NpgsqlTypes;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.Postgres;

/// <summary>A search as one statement, with the fields it highlights in the order of their result columns.</summary>
/// <param name="Sql">The statement.</param>
/// <param name="Parameters">Its parameters.</param>
/// <param name="HighlightFields">The fields whose highlights follow the fixed columns, in order.</param>
internal sealed record SearchStatement(string Sql, SqlParameters Parameters, IReadOnlyList<string> HighlightFields);

/// <summary>
/// Builds the statement of a search (design document 02, section 5): a lexical top K and a dense top K, each as a
/// CTE, fused in SQL by weighted sum of min-max normalised scores or by reciprocal rank, the rank features added, and
/// the page ordered and cut, all in one round trip. A single leg is returned as it ranks. A regular expression alone
/// returns its matches in reading order.
/// </summary>
internal static class HybridSqlBuilder
{
    /// <summary>The columns every result row starts with, in order.</summary>
    public const int FixedColumns = 10;

    /// <summary>How many more neighbours than asked for the vector index returns before ties are broken by id.</summary>
    public const int DenseSlack = 32;

    /// <summary>Builds the statement.</summary>
    /// <exception cref="CapabilityNotSupportedException">The request asks for a fusion strategy the store does not have.</exception>
    public static SearchStatement Build(SearchRequest request, CollectionSchema schema, string providerKey)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(schema);

        var parameters = new SqlParameters();
        var workspace = parameters.Add(request.Scope.Workspace.Value, NpgsqlDbType.Uuid);
        var datasets = parameters.Add(request.Scope.Datasets.Select(dataset => dataset.Value).ToArray(), NpgsqlDbType.Array | NpgsqlDbType.Uuid);
        var filter = SqlFilterTranslator.Translate(request.Filter, parameters);
        var conditions = new StringBuilder($"t.workspace_id = {workspace} AND t.dataset_id = ANY({datasets}) AND {filter}");
        if (!request.IncludeUnavailable)
        {
            conditions.Append(" AND t.available");
        }

        if (request.Regex is { } regex)
        {
            var text = regex.Field == IndexFields.Id ? "t.id" : $"prismrag_search_text(t.fields #> {parameters.Path(regex.Field)})";
            conditions.Append(CultureInfo.InvariantCulture, $" AND coalesce({text} {(regex.IgnoreCase ? "~*" : "~")} {parameters.Text(regex.Pattern)}, false)");
        }

        var scope = conditions.ToString();
        var ctes = new List<string>();
        var lexical = request.Lexical is { } lexicalQuery ? LexicalQueryTranslator.Translate(lexicalQuery, schema, parameters) : null;
        var legs = 0;

        if (request.Lexical is { } query)
        {
            legs++;
            if (lexical is null)
            {
                ctes.Add("lexical AS (SELECT NULL::text AS id, NULL::double precision AS score WHERE FALSE)");
            }
            else
            {
                ctes.Add($"lexq AS (SELECT {lexical.QueryColumns()})");
                ctes.Add($"""
                    lexical AS (
                        SELECT t.id, ls.score
                        FROM {schema.Table} AS t
                        CROSS JOIN lexq
                        {lexical.Scoring()}
                        WHERE {scope} AND {lexical.Prefilter()} AND {lexical.Qualifies()}
                        ORDER BY ls.score DESC, t.id
                        LIMIT {parameters.Add(query.K, NpgsqlDbType.Integer)})
                    """);
            }
        }

        if (request.Dense is { } dense)
        {
            legs++;
            var vector = schema.Vector ?? throw new PermanentPortException($"The collection '{schema.Name}' has no vector to search.");
            if (dense.Vector.Length != vector.Dimensions)
            {
                throw new PermanentPortException($"The query vector has {dense.Vector.Length} dimensions; the collection '{schema.Name}' holds vectors of {vector.Dimensions}.");
            }

            var probe = $"CAST({parameters.Add(dense.Vector.ToArray(), NpgsqlDbType.Array | NpgsqlDbType.Real)} AS vector)";
            var (distance, similarity) = vector.Metric switch
            {
                VectorMetric.DotProduct => ($"t.embedding <#> {probe}", $"-(t.embedding <#> {probe})"),
                VectorMetric.Euclidean => ($"t.embedding <-> {probe}", $"-(t.embedding <-> {probe})"),
                _ => ($"t.embedding <=> {probe}", $"1 - (t.embedding <=> {probe})"),
            };
            var minimum = dense.MinimumSimilarity is { } floor ? $"WHERE d.score >= {parameters.Add(floor, NpgsqlDbType.Double)}" : string.Empty;
            ctes.Add($"""
                dense AS (
                    SELECT d.id, d.score
                    FROM (
                        SELECT t.id, ({similarity})::double precision AS score
                        FROM {schema.Table} AS t
                        WHERE {scope} AND t.embedding IS NOT NULL
                        ORDER BY {distance}
                        LIMIT {parameters.Add(dense.K + DenseSlack, NpgsqlDbType.Integer)}) AS d
                    {minimum}
                    ORDER BY d.score DESC, d.id
                    LIMIT {parameters.Add(dense.K, NpgsqlDbType.Integer)})
                """);
        }

        var readingOrder = legs == 0;
        if (readingOrder)
        {
            ctes.Add($"""
                candidates AS (
                    SELECT t.id, 1.0::double precision AS score, NULL::double precision AS lexical_score, NULL::double precision AS dense_score,
                        row_number() OVER (ORDER BY t.document_id NULLS FIRST, {Number("t.fields -> 'ordinal'")}, t.id) AS position
                    FROM {schema.Table} AS t
                    WHERE {scope}
                    ORDER BY position
                    LIMIT {parameters.Add(request.Offset + request.Limit, NpgsqlDbType.Integer)})
                """);
        }
        else if (legs == 1)
        {
            ctes.Add(request.Lexical is not null
                ? "candidates AS (SELECT id, score, score AS lexical_score, NULL::double precision AS dense_score, 0::bigint AS position FROM lexical)"
                : "candidates AS (SELECT id, score, NULL::double precision AS lexical_score, score AS dense_score, 0::bigint AS position FROM dense)");
        }
        else
        {
            ctes.Add(Fusion(request.Fusion, parameters, providerKey));
        }

        var highlights = new List<string>();
        var columns = new StringBuilder();
        if (request.Highlight is { } highlight && lexical is not null)
        {
            var options = parameters.Text(HeadlineOptions(highlight));
            var terms = lexical.HighlightQuery("t");
            foreach (var field in highlight.Fields.Where(schema.IsText).Distinct(StringComparer.Ordinal))
            {
                columns.Append(CultureInfo.InvariantCulture, $",\n    CASE WHEN t.{CollectionSchema.TextColumn(field)} @@ {terms} THEN ts_headline(t.ts_config, prismrag_search_text(t.fields -> {parameters.Text(field)}), {terms}, {options}) END");
                highlights.Add(field);
            }
        }

        var vectors = request.Fields.IncludeVectors && schema.Vector is not null ? "t.embedding::real[]" : "NULL::real[]";
        var order = readingOrder ? "c.position" : "score DESC, t.id";
        var sql = $"""
            WITH {string.Join(",\n", ctes)}
            SELECT t.id, t.dataset_id, t.document_id, t.generation, t.fields, {vectors},
                (c.score + {Boost(request.RankFeatures, parameters)})::double precision AS score, c.lexical_score, c.dense_score, count(*) OVER () AS total{columns}
            FROM candidates AS c
            JOIN {schema.Table} AS t ON t.workspace_id = {workspace} AND t.id = c.id
            ORDER BY {order}
            LIMIT {parameters.Add(request.Limit, NpgsqlDbType.Integer)} OFFSET {parameters.Add(request.Offset, NpgsqlDbType.Integer)}
            """;
        return new SearchStatement(sql, parameters, highlights);
    }

    /// <summary>A JSON value as a number, zero when it is not one.</summary>
    public static string Number(string json) => $"coalesce(CASE WHEN jsonb_typeof({json}) = 'number' THEN ({json})::double precision END, 0)";

    /// <summary>
    /// The two legs fused, as the CTE <c>candidates</c>. Weighted sum: each leg scaled to 0–1 by its own lowest and
    /// highest score (a leg of equal scores counts as all 1), times its weight, added. Reciprocal rank: the weight of
    /// each leg over the rank constant plus the rank in that leg, counted from 1.
    /// </summary>
    private static string Fusion(FusionSpec fusion, SqlParameters parameters, string providerKey)
    {
        string Normalised(string leg) => fusion.Strategy switch
        {
            FusionSpec.ReciprocalRankStrategy =>
                $"SELECT id, score, ({parameters.Add(fusion.RankConstant, NpgsqlDbType.Integer)} + row_number() OVER (ORDER BY score DESC, id))::double precision AS n FROM {leg}",
            FusionSpec.WeightedSumStrategy =>
                $"SELECT id, score, coalesce((score - min(score) OVER ()) / nullif(max(score) OVER () - min(score) OVER (), 0), 1.0) AS n FROM {leg}",
            _ => throw new CapabilityNotSupportedException(providerKey, $"fusion strategy '{fusion.Strategy}'"),
        };

        var lexicalWeight = parameters.Add(fusion.LexicalWeight, NpgsqlDbType.Double);
        var denseWeight = parameters.Add(fusion.DenseWeight, NpgsqlDbType.Double);

        // For reciprocal rank n is the rank constant plus the rank, which the weight is divided by; for a weighted sum
        // n is the normalised score, which the weight multiplies.
        var lexicalPart = fusion.Strategy == FusionSpec.ReciprocalRankStrategy ? $"{lexicalWeight} / l.n" : $"{lexicalWeight} * l.n";
        var densePart = fusion.Strategy == FusionSpec.ReciprocalRankStrategy ? $"{denseWeight} / d.n" : $"{denseWeight} * d.n";
        return $"""
            candidates AS (
                SELECT coalesce(l.id, d.id) AS id, coalesce({lexicalPart}, 0) + coalesce({densePart}, 0) AS score,
                    l.score AS lexical_score, d.score AS dense_score, 0::bigint AS position
                FROM ({Normalised("lexical")}) AS l
                FULL JOIN ({Normalised("dense")}) AS d ON d.id = l.id)
            """;
    }

    /// <summary>The rank features of a record: the priority times its weight, plus each tag's weight times the record's feature for it.</summary>
    private static string Boost(RankFeatures? features, SqlParameters parameters)
    {
        if (features is null)
        {
            return "0";
        }

        var priority = $"{parameters.Add(features.PriorityWeight, NpgsqlDbType.Double)} * {Number($"t.fields -> '{IndexFields.Priority}'")}";
        if (features.TagWeights.Count == 0)
        {
            return $"({priority})";
        }

        var tags = features.TagWeights.Select(tag =>
            $"{parameters.Add(tag.Value, NpgsqlDbType.Double)} * {Number($"t.fields #> {parameters.Add(new[] { IndexFields.TagFeatures, tag.Key }, NpgsqlDbType.Array | NpgsqlDbType.Text)}")}");
        return $"({priority} + ({string.Join(" + ", tags)}))";
    }

    /// <summary>The options of <c>ts_headline</c>: the tags, and fragments of about the size asked for.</summary>
    private static string HeadlineOptions(HighlightSpec spec)
    {
        static string Quoted(string value) => $"\"{value.Replace("\"", string.Empty, StringComparison.Ordinal)}\"";
        var maximumWords = Math.Max(4, spec.FragmentSize / 6);
        var minimumWords = Math.Max(1, maximumWords / 4);
        return string.Create(
            CultureInfo.InvariantCulture,
            $"StartSel={Quoted(spec.PreTag)}, StopSel={Quoted(spec.PostTag)}, MaxWords={maximumWords}, MinWords={minimumWords}, MaxFragments={Math.Max(1, spec.MaximumFragments)}, FragmentDelimiter={Quoted(FragmentDelimiter)}");
    }

    /// <summary>What separates the fragments <c>ts_headline</c> returns, so that they can be told apart.</summary>
    public const string FragmentDelimiter = " |~| ";
}
