using System.Data.Common;
using Microsoft.Extensions.Configuration;
using Npgsql;
using PrismRag.Abstractions.Search;
using PrismRag.Plugins.Search.Postgres;

namespace PrismRag.Migrator;

/// <summary>
/// The step "ensure search collections" (WP-3.3): when the deployment's search store is the PostgreSQL plugin, the
/// chunk collection of every vector dimension the datasets use exists before the hosts start, so that the first
/// search after an upgrade does not wait for a collection to be built. A host still ensures a collection for a
/// dimension that a dataset created later brings.
/// </summary>
/// <param name="configuration">The migrator's configuration, which says which search store the hosts use.</param>
internal sealed class SearchCollectionsSeed(IConfiguration configuration) : ISeed
{
    /// <summary>The setting that selects the search store.</summary>
    public const string ProviderSetting = "PrismRag:Plugins:SearchIndex:Provider";

    /// <summary>The section of the search store's options.</summary>
    public const string OptionsSection = "PrismRag:Plugins:SearchIndex:Options";

    /// <inheritdoc />
    public string Name => "search-collections";

    /// <inheritdoc />
    public int Order => 100;

    /// <inheritdoc />
    public async Task ApplyAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        // The PostgreSQL search store keeps its collections in the platform's database, so a MySQL database has none:
        // the hosts create a collection when its first dataset needs it.
        if (connection is not NpgsqlConnection postgres
            || !string.Equals(configuration[ProviderSetting], SearchPostgresPlugin.ProviderKey, StringComparison.Ordinal))
        {
            return;
        }

        var options = configuration.GetSection(OptionsSection).Get<PostgresSearchOptions>() ?? new PostgresSearchOptions();
        var dimensions = new List<int>();
        var command = new NpgsqlCommand("SELECT DISTINCT embedding_dimensions FROM datasets WHERE deleted_at IS NULL ORDER BY 1", postgres);
        await using (command.ConfigureAwait(false))
        {
            var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
            await using (reader.ConfigureAwait(false))
            {
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    dimensions.Add(reader.GetInt32(0));
                }
            }
        }

        foreach (var dimension in dimensions)
        {
            await PostgresSearchCollections.EnsureAsync(postgres, ChunkCollection.Spec(dimension), options, cancellationToken).ConfigureAwait(false);
        }
    }
}
