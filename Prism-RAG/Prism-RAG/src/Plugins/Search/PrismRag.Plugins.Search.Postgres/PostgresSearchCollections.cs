using Npgsql;
using NpgsqlTypes;
using PrismRag.Abstractions.Search;

namespace PrismRag.Plugins.Search.Postgres;

/// <summary>
/// Ensures collections on a connection the caller holds, as the migrator does after it has applied the plugin's
/// scripts: the same operation as <see cref="ISearchIndexProvider.EnsureCollectionAsync"/>, without a provider.
/// </summary>
public static class PostgresSearchCollections
{
    /// <summary>Creates the collection if it is missing and adds the fields it lacks.</summary>
    /// <param name="connection">An open connection; its role must be allowed to run the ensure function.</param>
    /// <param name="spec">The collection.</param>
    /// <param name="options">The partitions and HNSW parameters of a new collection; the defaults when null.</param>
    /// <param name="cancellationToken">Stops the operation.</param>
    /// <exception cref="Abstractions.Errors.PermanentPortException">The database refused the description, for example a field that exists with another type.</exception>
    public static async Task EnsureAsync(NpgsqlConnection connection, CollectionSpec spec, PostgresSearchOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(spec);
        var (sql, parameters) = EnsureStatement(spec, options ?? new PostgresSearchOptions());
        var command = new NpgsqlCommand(sql, connection);
        await using (command.ConfigureAwait(false))
        {
            parameters.ApplyTo(command);
            try
            {
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (PostgresException exception) when (!cancellationToken.IsCancellationRequested)
            {
                throw SearchDatabase.Translate(exception);
            }
        }
    }

    /// <summary>The call of the ensure function for a collection.</summary>
    internal static (string Sql, SqlParameters Parameters) EnsureStatement(CollectionSpec spec, PostgresSearchOptions options)
    {
        var parameters = new SqlParameters();
        var sql = $"SELECT {SearchPostgresSchema.EnsureFunction}({parameters.Text(spec.Name.Value)}, {parameters.Json(CollectionSchema.Describe(spec.Fields))}, "
            + $"{parameters.Add(options.Partitions, NpgsqlDbType.Integer)}, {parameters.Add(options.HnswM, NpgsqlDbType.Integer)}, {parameters.Add(options.HnswEfConstruction, NpgsqlDbType.Integer)})";
        return (sql, parameters);
    }
}
