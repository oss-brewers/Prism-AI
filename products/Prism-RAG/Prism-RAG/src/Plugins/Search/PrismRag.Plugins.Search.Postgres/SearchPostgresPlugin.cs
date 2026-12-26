using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using PrismRag.Abstractions.Plugins;
using PrismRag.Plugins.Sdk;
using PrismRag.Plugins.Search.Postgres;

[assembly: PrismRagPlugin(typeof(SearchPostgresPlugin))]

namespace PrismRag.Plugins.Search.Postgres;

/// <summary>The search store on PostgreSQL, under the provider key <c>postgres</c>.</summary>
public sealed class SearchPostgresPlugin() : PrismRagPluginBase(PluginId, "PostgreSQL search index", PortId.SearchIndex)
{
    /// <summary>The id of the plugin, as it is listed in <c>Prism:Rag:Plugins:Load:Enabled</c>.</summary>
    public const string PluginId = "search.postgres";

    /// <summary>The provider key, as it is set in <c>Prism:Rag:Plugins:SearchIndex:Provider</c>.</summary>
    public const string ProviderKey = "postgres";

    /// <inheritdoc />
    protected override string? License => "Apache-2.0";

    /// <inheritdoc />
    protected override Type? OptionsType => typeof(PostgresSearchOptions);

    /// <inheritdoc />
    public override void Register(IPluginBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Services.TryAddSingleton(TimeProvider.System);
        builder.Services.TryAddSingleton<SearchDatabase>();
        builder
            .AddSearchIndexProvider<PostgresSearchIndexProvider>(ProviderKey)
            .AddHealthCheck<SearchDatabaseHealthCheck>(SearchDatabaseHealthCheck.Name);
    }
}

/// <summary>Healthy while the search database answers.</summary>
internal sealed class SearchDatabaseHealthCheck(SearchDatabase database) : IHealthCheck
{
    /// <summary>The name the check is reported under.</summary>
    public const string Name = "search.postgres";

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            await database.RunAsync(null, async (connection, transaction) =>
            {
                var command = SearchDatabase.Command(connection, transaction, "SELECT 1");
                await using (command.ConfigureAwait(false))
                {
                    return await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
                }
            }, cancellationToken).ConfigureAwait(false);
            return HealthCheckResult.Healthy();
        }
        catch (Exception exception) when (exception is Npgsql.NpgsqlException or Abstractions.Errors.TransientPortException or Abstractions.Errors.PermanentPortException or TimeoutException)
        {
            return new HealthCheckResult(context?.Registration.FailureStatus ?? HealthStatus.Unhealthy, "The search database cannot be reached.", exception);
        }
    }
}
