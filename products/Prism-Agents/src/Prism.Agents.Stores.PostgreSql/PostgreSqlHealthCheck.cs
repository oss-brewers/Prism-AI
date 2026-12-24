using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Npgsql;
using Prism.Agents.Diagnostics;
using Prism.Agents.Stores.PostgreSql.Internal;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary><c>prism-agents-stores</c> on PostgreSQL (design 11, section 7; WP-8.2): the shared database answers a bounded query within the check's
/// time limit, and its schema version is one this build supports. The query reads <c>prism_agents.schema_info</c>, which no tenant owns, and the
/// description names neither the server nor the connection string. Unhealthy takes the instance out of rotation.</summary>
internal sealed class PostgreSqlHealthCheck(ITenantConnectionResolver connections, IOptions<PostgreSqlStoreOptions> options) : IComponentHealthCheck
{
    public string Name => "prism-agents-stores";

    public bool Required => true;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        string? version;
        try
        {
            await using var connection = await PostgreSqlDatabase.AsNpgsql(connections.SharedDatabase).OpenConnectionAsync(cancellationToken);
            await using var command = new NpgsqlCommand("SELECT version FROM prism_agents.schema_info WHERE component = 'prism_agents'", connection)
            {
                CommandTimeout = Math.Max(1, (int)Math.Ceiling(options.Value.CommandTimeout.TotalSeconds)),
            };
            version = await command.ExecuteScalarAsync(cancellationToken) as string;
        }
        catch (Exception e) when (e is NpgsqlException or TimeoutException or System.Net.Sockets.SocketException)
        {
            // The exception's message can name the server; the description does not.
            return HealthCheckResult.Unhealthy("The database of the stores did not answer.");
        }

        return SchemaGuard.Problem(version) is { } problem
            ? HealthCheckResult.Unhealthy(problem)
            : HealthCheckResult.Healthy($"The database of the stores answers, at schema version {version}.");
    }
}
