using System.Data.Common;
using Microsoft.Extensions.Configuration;
using Prism.Gateway.Stores.PostgreSql;
using PrismRag.Infrastructure.Models;

namespace PrismRag.Migrator;

/// <summary>
/// The step "Prism Gateway's schema" (C2.1): the gateway's own migrations (the schema
/// <c>prism_gateway</c> and its roles, under the gateway's advisory lock) are applied with Prism-RAG's, under the owner's
/// connection, so that the hosts find the gateway's stores ready. Applying them again changes nothing.
/// </summary>
/// <param name="configuration">The migrator's configuration, which says which path to a model the hosts take.</param>
/// <param name="connectionString">The owner's connection string.</param>
/// <param name="clock">The clock, for the gateway's monthly partitions.</param>
internal sealed class GatewaySchemaSeed(IConfiguration configuration, string connectionString, TimeProvider clock) : ISeed
{
    /// <inheritdoc />
    public string Name => "gateway-schema";

    /// <inheritdoc />
    public int Order => 10;

    /// <inheritdoc />
    public async Task ApplyAsync(DbConnection connection, CancellationToken cancellationToken)
    {
        if (string.Equals(configuration[ModelPathRegistration.StoreKey], "memory", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        await GatewayMigrator.MigrateAsync(connectionString, clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);

        // The hosts' gateway sessions start in the gateway's application role (ModelPathRegistration.InGatewayRole), which
        // the role they connect as must be able to take. A role without the right to grant it is left as the database's
        // administrator made it.
        var grant = connection.CreateCommand();
        await using (grant.ConfigureAwait(false))
        {
            grant.CommandText = GrantGatewayRole;
            await grant.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private const string GrantGatewayRole = $"""
        DO $grant$
        BEGIN
            GRANT {ModelPathRegistration.GatewayApplicationRole} TO CURRENT_USER;
        EXCEPTION WHEN insufficient_privilege OR invalid_grant_operation THEN NULL;
        END
        $grant$
        """;
}
