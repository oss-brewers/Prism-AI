using System.Collections.Concurrent;
using PrismRag.Abstractions.Documents;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.Postgres;

/// <summary>
/// The search store on PostgreSQL (design document 02, section 5). A collection is a table of its own, hash-partitioned
/// by workspace, created and extended through the function the migrator installed; its fields are read from the
/// register and kept for a minute, so that a field another host added is seen soon after.
/// </summary>
internal sealed class PostgresSearchIndexProvider : ISearchIndexProvider
{
    /// <summary>Everything the store can do.</summary>
    public const SearchCapabilities AllCapabilities =
        SearchCapabilities.Lexical | SearchCapabilities.Dense | SearchCapabilities.ServerSideFusion | SearchCapabilities.RankFeatures
        | SearchCapabilities.Regex | SearchCapabilities.FilterPushdown | SearchCapabilities.Highlight | SearchCapabilities.Facets
        | SearchCapabilities.OrderedScan | SearchCapabilities.PartialUpdate | SearchCapabilities.ServerSideAnalysis | SearchCapabilities.AddFields;

    private static readonly TimeSpan _schemaLifetime = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<CollectionName, (CollectionSchema Schema, DateTimeOffset ReadAt)> _schemas = new();
    private readonly TimeProvider _timeProvider;

    public PostgresSearchIndexProvider(SearchDatabase database, TimeProvider timeProvider, IEnumerable<ITextAnalyzer> analyzers)
        : this(database, timeProvider, SearchCapabilities.None, analyzers)
    {
    }

    /// <summary>A store that pretends not to have some capabilities, as the masked runs of the conformance kit need.</summary>
    internal PostgresSearchIndexProvider(SearchDatabase database, TimeProvider timeProvider, SearchCapabilities masked, IEnumerable<ITextAnalyzer>? analyzers = null)
    {
        Database = database ?? throw new ArgumentNullException(nameof(database));
        _timeProvider = timeProvider ?? throw new ArgumentNullException(nameof(timeProvider));
        Capabilities = AllCapabilities & ~masked;
        Tokens = new PreAnalysis(analyzers ?? []);
    }

    /// <inheritdoc />
    public string Key => SearchPostgresPlugin.ProviderKey;

    /// <inheritdoc />
    public SearchCapabilities Capabilities { get; }

    internal SearchDatabase Database { get; }

    /// <summary>The analysis of the text of the languages PostgreSQL has no configuration for.</summary>
    internal PreAnalysis Tokens { get; }

    /// <inheritdoc />
    public async Task EnsureCollectionAsync(CollectionSpec spec, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(spec);
        var (sql, parameters) = PostgresSearchCollections.EnsureStatement(spec, Database.Options);
        await Database.RunAsync<bool>(null, async (connection, transaction) =>
        {
            var command = SearchDatabase.Command(connection, transaction, sql, parameters);
            await using (command.ConfigureAwait(false))
            {
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken).ConfigureAwait(false);
        _schemas.TryRemove(spec.Name, out _);
    }

    /// <inheritdoc />
    public async Task DropCollectionAsync(CollectionName name, CancellationToken cancellationToken)
    {
        var parameters = new SqlParameters();
        var sql = $"SELECT {SearchPostgresSchema.DropFunction}({parameters.Text(name.Value)})";
        await Database.RunAsync<bool>(null, async (connection, transaction) =>
        {
            var command = SearchDatabase.Command(connection, transaction, sql, parameters);
            await using (command.ConfigureAwait(false))
            {
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return true;
        }, cancellationToken).ConfigureAwait(false);
        _schemas.TryRemove(name, out _);
    }

    /// <inheritdoc />
    public ISearchIndex GetIndex(CollectionName name) => new PostgresSearchIndex(this, name);

    /// <inheritdoc />
    public async Task<IReadOnlyList<CollectionName>> ListCollectionsAsync(CancellationToken cancellationToken)
    {
        // The register names every collection the ensure function made; it holds no row of a workspace.
        var sql = $"SELECT name FROM {SearchPostgresSchema.CollectionsTable} ORDER BY name COLLATE \"C\"";
        return await Database.RunAsync(null, async (connection, transaction) =>
        {
            var names = new List<CollectionName>();
            var command = SearchDatabase.Command(connection, transaction, sql);
            await using (command.ConfigureAwait(false))
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        names.Add(new CollectionName(reader.GetString(0)));
                    }
                }
            }

            return (IReadOnlyList<CollectionName>)names;
        }, cancellationToken, everyWorkspace: true).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<CollectionStats> GetStatsAsync(CollectionName name, CancellationToken cancellationToken)
    {
        var schema = await SchemaAsync(name, cancellationToken).ConfigureAwait(false);
        var parameters = new SqlParameters();
        var sql = $"SELECT (SELECT count(*) FROM {schema.Table}), (SELECT coalesce(sum(pg_total_relation_size(relid)), 0)::bigint FROM pg_partition_tree(CAST({parameters.Text(name.Value)} AS regclass)))";
        return await Database.RunAsync(null, async (connection, transaction) =>
        {
            var command = SearchDatabase.Command(connection, transaction, sql, parameters);
            await using (command.ConfigureAwait(false))
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                    return new CollectionStats(reader.GetInt64(0), reader.GetInt64(1));
                }
            }
        }, cancellationToken, everyWorkspace: true).ConfigureAwait(false);
    }

    /// <summary>Refuses what the store does not declare.</summary>
    /// <exception cref="CapabilityNotSupportedException">The capability is not declared.</exception>
    internal void Require(SearchCapabilities capability)
    {
        if (!Capabilities.HasFlag(capability))
        {
            throw new CapabilityNotSupportedException(Key, capability.ToString());
        }
    }

    /// <summary>The fields of a collection, from the register.</summary>
    /// <exception cref="CollectionNotFoundException">The collection does not exist.</exception>
    internal async Task<CollectionSchema> SchemaAsync(CollectionName name, CancellationToken cancellationToken)
    {
        var now = _timeProvider.GetUtcNow();
        if (_schemas.TryGetValue(name, out var cached) && now - cached.ReadAt < _schemaLifetime)
        {
            return cached.Schema;
        }

        var parameters = new SqlParameters();
        var sql = $"SELECT fields FROM {SearchPostgresSchema.CollectionsTable} WHERE name = {parameters.Text(name.Value)}";
        var json = await Database.RunAsync(null, async (connection, transaction) =>
        {
            var command = SearchDatabase.Command(connection, transaction, sql, parameters);
            await using (command.ConfigureAwait(false))
            {
                return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false) as string;
            }
        }, cancellationToken).ConfigureAwait(false);

        var schema = json is null
            ? throw CollectionNotFoundException.For(name.ToString())
            : CollectionSchema.Read(name, json);
        _schemas[name] = (schema, now);
        return schema;
    }
}
