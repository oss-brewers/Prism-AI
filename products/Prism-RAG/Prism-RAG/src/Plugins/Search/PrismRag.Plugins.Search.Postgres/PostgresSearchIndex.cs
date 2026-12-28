using System.Runtime.CompilerServices;
using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Search.Postgres;

/// <summary>
/// The records of one collection. Every statement names the scope's workspace and datasets itself, besides the
/// row-level security the transaction is under, so that a query cannot reach another workspace even through a
/// filter, and the partition of the workspace is the only one read.
/// </summary>
internal sealed class PostgresSearchIndex(PostgresSearchIndexProvider provider, CollectionName name) : ISearchIndex
{
    private const string RecordColumns = "t.id, t.dataset_id, t.document_id, t.generation, t.fields";

    /// <inheritdoc />
    public async Task UpsertAsync(IReadOnlyList<IndexRecord> records, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(records);
        if (records.Count == 0)
        {
            return;
        }

        var schema = await provider.SchemaAsync(name, cancellationToken).ConfigureAwait(false);
        var dimensions = schema.Vector?.Dimensions;
        foreach (var record in records)
        {
            if (string.IsNullOrEmpty(record.Id) || record.Workspace.IsEmpty || record.Dataset.IsEmpty)
            {
                throw new PermanentPortException("A record needs an id, a workspace and a dataset.");
            }

            if (!record.Vector.IsEmpty && record.Vector.Length != dimensions)
            {
                throw new PermanentPortException(
                    $"The record '{record.Id}' has a vector of {record.Vector.Length} dimensions; the collection '{name}' holds vectors of {dimensions?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "none"}.");
            }
        }

        // The last of two records with the same id wins, as two upserts one after the other would have it.
        var latest = records
            .Select((record, position) => (record, position))
            .GroupBy(item => (item.record.Workspace, item.record.Id))
            .Select(group => group.MaxBy(item => item.position).record)
            .OrderBy(record => record.Workspace)
            .ThenBy(record => record.Id, StringComparer.Ordinal)
            .ToList();

        var withVector = dimensions is not null;
        var vectorColumn = withVector ? ", embedding" : string.Empty;
        var vectorValue = withVector ? ", CAST(embedding AS vector)" : string.Empty;
        var vectorUpdate = withVector ? ", embedding = EXCLUDED.embedding" : string.Empty;

        await provider.Database.RunAsync<bool>(null, async (connection, transaction) =>
        {
            await ExecuteAsync(connection, transaction, """
                CREATE TEMPORARY TABLE prismrag_search_staging (
                    tenant_id text COLLATE "C" NOT NULL, id text COLLATE "C" NOT NULL, dataset_id uuid NOT NULL, document_id uuid NULL,
                    generation integer NOT NULL, fields jsonb NOT NULL, embedding real[] NULL) ON COMMIT DROP
                """, null, cancellationToken).ConfigureAwait(false);

            var importer = await connection.BeginBinaryImportAsync(
                "COPY prismrag_search_staging (tenant_id, id, dataset_id, document_id, generation, fields, embedding) FROM STDIN (FORMAT BINARY)",
                cancellationToken).ConfigureAwait(false);
            await using (importer.ConfigureAwait(false))
            {
                foreach (var record in latest)
                {
                    await importer.StartRowAsync(cancellationToken).ConfigureAwait(false);
                    await importer.WriteAsync(record.Workspace.Value, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                    await importer.WriteAsync(record.Id, NpgsqlDbType.Text, cancellationToken).ConfigureAwait(false);
                    await importer.WriteAsync(record.Dataset.Value, NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
                    if (record.Document is { } document)
                    {
                        await importer.WriteAsync(document.Value, NpgsqlDbType.Uuid, cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await importer.WriteNullAsync(cancellationToken).ConfigureAwait(false);
                    }

                    await importer.WriteAsync(record.Generation, NpgsqlDbType.Integer, cancellationToken).ConfigureAwait(false);
                    await importer.WriteAsync(FieldCodec.Encode(provider.Tokens.With(record.Fields, schema)), NpgsqlDbType.Jsonb, cancellationToken).ConfigureAwait(false);
                    if (record.Vector.IsEmpty)
                    {
                        await importer.WriteNullAsync(cancellationToken).ConfigureAwait(false);
                    }
                    else
                    {
                        await importer.WriteAsync(record.Vector.ToArray(), NpgsqlDbType.Array | NpgsqlDbType.Real, cancellationToken).ConfigureAwait(false);
                    }
                }

                await importer.CompleteAsync(cancellationToken).ConfigureAwait(false);
            }

            // The row-level security checks each row against the workspace of the transaction: one statement per workspace.
            foreach (var workspace in latest.Select(record => record.Workspace).Distinct())
            {
                await SearchDatabase.SetWorkspaceAsync(connection, transaction, workspace, cancellationToken).ConfigureAwait(false);
                var parameters = new SqlParameters();
                var sql = $"""
                    INSERT INTO {schema.Table} (tenant_id, id, dataset_id, document_id, generation, fields{vectorColumn})
                    SELECT tenant_id, id, dataset_id, document_id, generation, fields{vectorValue}
                    FROM prismrag_search_staging
                    WHERE tenant_id = {parameters.Add(workspace.Value, NpgsqlDbType.Text)}
                    ORDER BY id
                    ON CONFLICT (tenant_id, id) DO UPDATE SET
                        dataset_id = EXCLUDED.dataset_id, document_id = EXCLUDED.document_id, generation = EXCLUDED.generation,
                        fields = EXCLUDED.fields{vectorUpdate}
                    """;
                await ExecuteAsync(connection, transaction, sql, parameters, cancellationToken).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<long> DeleteAsync(IndexScope scope, Filter filter, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(filter);
        var schema = await provider.SchemaAsync(name, cancellationToken).ConfigureAwait(false);
        var parameters = new SqlParameters();
        var sql = $"DELETE FROM {schema.Table} AS t WHERE {Scope(scope, parameters)} AND {SqlFilterTranslator.Translate(filter, parameters)}";
        return await provider.Database.RunAsync(scope.Workspace, (connection, transaction) => ExecuteAsync(connection, transaction, sql, parameters, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<long> PatchAsync(IndexScope scope, Filter filter, RecordPatch patch, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(patch);
        provider.Require(SearchCapabilities.PartialUpdate);
        if (patch.Set.Keys.Concat(patch.Remove).FirstOrDefault(field => FieldCodec.ScopeFields.Contains(field) || field == IndexFields.Vector) is { } fixedField)
        {
            throw new PermanentPortException($"The field '{fixedField}' cannot be patched; write the record again instead.");
        }

        var schema = await provider.SchemaAsync(name, cancellationToken).ConfigureAwait(false);
        var parameters = new SqlParameters();
        var set = parameters.Json(FieldCodec.Encode(patch.Set));
        // A change to the text or to its language leaves the pre-analysed tokens behind: they go, and the text is analysed as it is.
        var reanalysed = patch.Set.Keys.Concat(patch.Remove).Any(field => schema.IsText(field) || field == IndexFields.Language);
        var remove = parameters.Add((reanalysed ? [.. patch.Remove, SearchPostgresSchema.TokensKey] : patch.Remove).ToArray(), NpgsqlDbType.Array | NpgsqlDbType.Text);
        var sql = $"UPDATE {schema.Table} AS t SET fields = (t.fields || {set}) - {remove} WHERE {Scope(scope, parameters)} AND {SqlFilterTranslator.Translate(filter, parameters)}";
        return await provider.Database.RunAsync(scope.Workspace, (connection, transaction) => ExecuteAsync(connection, transaction, sql, parameters, cancellationToken), cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IndexRecord?> GetAsync(IndexScope scope, string recordId, FieldSelection fields, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(fields);
        var schema = await provider.SchemaAsync(name, cancellationToken).ConfigureAwait(false);
        var parameters = new SqlParameters();
        var sql = $"SELECT {RecordColumns}, {Vectors(schema, fields)} FROM {schema.Table} AS t WHERE {Scope(scope, parameters)} AND t.id = {parameters.Text(recordId)}";
        return await provider.Database.RunAsync(scope.Workspace, async (connection, transaction) =>
        {
            var command = SearchDatabase.Command(connection, transaction, sql, parameters);
            await using (command.ConfigureAwait(false))
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    return await reader.ReadAsync(cancellationToken).ConfigureAwait(false) ? Record(reader, scope.Workspace, schema, fields) : null;
                }
            }
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<SearchResponse> SearchAsync(SearchRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var outcome = request.Validate();
        if (!outcome.IsValid)
        {
            throw new PermanentPortException($"The search request is not valid. {string.Join(" ", outcome.Issues.Select(issue => issue.Message))}");
        }

        RequireCapabilities(request);
        var schema = await provider.SchemaAsync(name, cancellationToken).ConfigureAwait(false);
        var statement = HybridSqlBuilder.Build(request, schema, provider.Key);
        var efSearch = Math.Max(provider.Database.Options.HnswEfSearch, (request.Dense?.K ?? 0) + HybridSqlBuilder.DenseSlack);

        return await provider.Database.RunAsync(request.Scope.Workspace, async (connection, transaction) =>
        {
            var command = SearchDatabase.Command(connection, transaction, statement.Sql, statement.Parameters);
            await using (command.ConfigureAwait(false))
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    var hits = new List<SearchHit>();
                    long? total = request.Offset == 0 ? 0 : null;
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        total = reader.GetInt64(9);
                        var highlights = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
                        for (var index = 0; index < statement.HighlightFields.Count; index++)
                        {
                            if (!await reader.IsDBNullAsync(HybridSqlBuilder.FixedColumns + index, cancellationToken).ConfigureAwait(false))
                            {
                                highlights[statement.HighlightFields[index]] =
                                    reader.GetString(HybridSqlBuilder.FixedColumns + index).Split(HybridSqlBuilder.FragmentDelimiter, StringSplitOptions.RemoveEmptyEntries);
                            }
                        }

                        hits.Add(new SearchHit(Record(reader, request.Scope.Workspace, schema, request.Fields), reader.GetDouble(6))
                        {
                            LexicalScore = await reader.IsDBNullAsync(7, cancellationToken).ConfigureAwait(false) ? null : reader.GetDouble(7),
                            DenseScore = await reader.IsDBNullAsync(8, cancellationToken).ConfigureAwait(false) ? null : reader.GetDouble(8),
                            Highlights = highlights,
                        });
                    }

                    return new SearchResponse(hits, total);
                }
            }
        }, cancellationToken, efSearch: request.Dense is null ? null : efSearch).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<IndexRecord> ScanAsync(ScanRequest request, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.OrderBy.Count > 0)
        {
            provider.Require(SearchCapabilities.OrderedScan);
        }

        var schema = await provider.SchemaAsync(name, cancellationToken).ConfigureAwait(false);
        var batch = Math.Clamp(request.BatchSize, 1, 10_000);
        var remaining = request.Limit ?? long.MaxValue;
        IReadOnlyList<object?>? last = null;

        while (remaining > 0)
        {
            var parameters = new SqlParameters();
            var keys = ScanKeys.For(request.OrderBy, parameters);
            var after = last is null ? "TRUE" : keys.After(last, parameters);
            var conditions = $"{Scope(request.Scope, parameters)} AND {SqlFilterTranslator.Translate(request.Filter, parameters)}{(request.IncludeUnavailable ? string.Empty : " AND t.available")} AND {after}";
            var size = (int)Math.Min(batch, remaining);
            var sql = $"""
                SELECT {RecordColumns}, {Vectors(schema, request.Fields)}{keys.Columns}
                FROM {schema.Table} AS t
                WHERE {conditions}
                ORDER BY {keys.OrderBy}
                LIMIT {parameters.Add(size, NpgsqlDbType.Integer)}
                """;
            var page = await provider.Database.RunAsync(request.Scope.Workspace, async (connection, transaction) =>
            {
                var rows = new List<(IndexRecord Record, IReadOnlyList<object?> Keys)>();
                var command = SearchDatabase.Command(connection, transaction, sql, parameters);
                await using (command.ConfigureAwait(false))
                {
                    var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                    await using (reader.ConfigureAwait(false))
                    {
                        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                        {
                            rows.Add((Record(reader, request.Scope.Workspace, schema, request.Fields), keys.Read(reader, firstColumn: 6)));
                        }
                    }
                }

                return rows;
            }, cancellationToken).ConfigureAwait(false);

            foreach (var (record, _) in page)
            {
                yield return record;
            }

            remaining -= page.Count;
            if (page.Count < size)
            {
                yield break;
            }

            last = page[^1].Keys;
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<FacetBucket>> FacetAsync(FacetRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        provider.Require(SearchCapabilities.Facets);
        var schema = await provider.SchemaAsync(name, cancellationToken).ConfigureAwait(false);
        var parameters = new SqlParameters();
        var values = ScanKeys.Column(request.Field) is { } column
            ? $"CASE WHEN {column} IS NULL THEN '[]'::jsonb ELSE jsonb_build_array(to_jsonb({FacetText(request.Field, column)})) END"
            : $"prismrag_search_values(t.fields #> {parameters.Path(request.Field)})";
        var sql = $"""
            SELECT v.e::text, count(*)
            FROM {schema.Table} AS t
            CROSS JOIN LATERAL (SELECT DISTINCT e FROM jsonb_array_elements({values}) AS x(e) WHERE e <> 'null'::jsonb) AS v
            WHERE {Scope(request.Scope, parameters)} AND {SqlFilterTranslator.Translate(request.Filter, parameters)}{(request.IncludeUnavailable ? string.Empty : " AND t.available")}
            GROUP BY v.e
            ORDER BY count(*) DESC, (jsonb_build_array(v.e) ->> 0) COLLATE "C"
            LIMIT {parameters.Add(Math.Max(0, request.MaximumBuckets), NpgsqlDbType.Integer)}
            """;
        var spec = schema.Find(request.Field);
        return await provider.Database.RunAsync(request.Scope.Workspace, async (connection, transaction) =>
        {
            var buckets = new List<FacetBucket>();
            var command = SearchDatabase.Command(connection, transaction, sql, parameters);
            await using (command.ConfigureAwait(false))
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        using var value = JsonDocument.Parse(reader.GetString(0));
                        if (FieldCodec.ToFilterValue(value.RootElement, spec) is { } bucket)
                        {
                            buckets.Add(new FacetBucket(bucket, reader.GetInt64(1)));
                        }
                    }
                }
            }

            return (IReadOnlyList<FacetBucket>)buckets;
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<ScopeRecordCount>> CountScopesAsync(TenantId? tenant, CancellationToken cancellationToken)
    {
        // One tenant's rows under its own row-level security, or every tenant's under the system scope.
        var schema = await provider.SchemaAsync(name, cancellationToken).ConfigureAwait(false);
        var parameters = new SqlParameters();
        var where = tenant is { } only ? $" WHERE t.tenant_id = {parameters.Add(only.Value, NpgsqlDbType.Text)}" : string.Empty;
        var sql = $"SELECT t.tenant_id, t.dataset_id, count(*) FROM {schema.Table} AS t{where} GROUP BY t.tenant_id, t.dataset_id ORDER BY t.tenant_id COLLATE \"C\", t.dataset_id";
        return await provider.Database.RunAsync(tenant, async (connection, transaction) =>
        {
            var counts = new List<ScopeRecordCount>();
            var command = SearchDatabase.Command(connection, transaction, sql, parameters);
            await using (command.ConfigureAwait(false))
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        counts.Add(new ScopeRecordCount(new TenantId(reader.GetString(0)), DatasetId.FromGuid(reader.GetGuid(1)), reader.GetInt64(2)));
                    }
                }
            }

            return (IReadOnlyList<ScopeRecordCount>)counts;
        }, cancellationToken, everyWorkspace: tenant is null).ConfigureAwait(false);
    }

    private static string Scope(IndexScope scope, SqlParameters parameters) =>
        $"t.tenant_id = {parameters.Add(scope.Workspace.Value, NpgsqlDbType.Text)} AND t.dataset_id = ANY({parameters.Add(scope.Datasets.Select(dataset => dataset.Value).ToArray(), NpgsqlDbType.Array | NpgsqlDbType.Uuid)})";

    private static string FacetText(string field, string column) => field switch
    {
        IndexFields.Generation or IndexFields.Id or IndexFields.TenantId => column,
        _ => SqlFilterTranslator.UuidText(column),
    };

    private static string Vectors(CollectionSchema schema, FieldSelection fields) =>
        fields.IncludeVectors && schema.Vector is not null ? "t.embedding::real[]" : "NULL::real[]";

    private static IndexRecord Record(NpgsqlDataReader reader, TenantId workspace, CollectionSchema schema, FieldSelection fields) => new()
    {
        Id = reader.GetString(0),
        Workspace = workspace,
        Dataset = new DatasetId(reader.GetGuid(1)),
        Document = reader.IsDBNull(2) ? null : new DocumentId(reader.GetGuid(2)),
        Generation = reader.GetInt32(3),
        Fields = FieldCodec.Decode(reader.GetString(4), schema, fields),
        Vector = reader.IsDBNull(5) ? default : reader.GetFieldValue<float[]>(5),
    };

    private static async Task<long> ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction transaction, string sql, SqlParameters? parameters, CancellationToken cancellationToken)
    {
        var command = SearchDatabase.Command(connection, transaction, sql, parameters);
        await using (command.ConfigureAwait(false))
        {
            return await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private void RequireCapabilities(SearchRequest request)
    {
        var legs = 0;
        if (request.Lexical is not null)
        {
            provider.Require(SearchCapabilities.Lexical);
            legs++;
        }

        if (request.Dense is { } dense)
        {
            provider.Require(SearchCapabilities.Dense);
            if (dense.Field != IndexFields.Vector)
            {
                provider.Require(SearchCapabilities.MultiVector);
            }

            legs++;
        }

        if (request.Sparse is not null)
        {
            provider.Require(SearchCapabilities.Sparse);
        }

        if (legs > 1)
        {
            provider.Require(SearchCapabilities.ServerSideFusion);
        }

        if (request.RankFeatures is not null)
        {
            provider.Require(SearchCapabilities.RankFeatures);
        }

        if (request.Regex is not null)
        {
            provider.Require(SearchCapabilities.Regex);
        }

        if (request.Highlight is not null)
        {
            provider.Require(SearchCapabilities.Highlight);
        }
    }
}
