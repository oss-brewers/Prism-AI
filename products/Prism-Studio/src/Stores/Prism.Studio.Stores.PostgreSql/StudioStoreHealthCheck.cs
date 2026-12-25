using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Prism.Studio.Stores.PostgreSql;

/// <summary><c>prism-studio-store</c>: PostgreSQL answers, and the schema <c>prism_studio</c> is at the version this build needs (L11, section 4).
/// It reports the kind of failure only, never an exception's message, which can hold a connection string.</summary>
public sealed class StudioStoreHealthCheck(StudioDataSource source) : IHealthCheck
{
    /// <summary>The check's name.</summary>
    public const string Name = "prism-studio-store";

    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var needed = StudioMigrator.Scripts().Count;
        try
        {
            await using var connection = await source.Inner.OpenConnectionAsync(cancellationToken);
            // Two statements: PostgreSQL resolves a table's name when it parses a statement, so a query of schema_info fails on a database
            // that has none, whatever condition guards it.
            await using var exists = connection.CreateCommand();
            exists.CommandText = "SELECT to_regclass('prism_studio.schema_info') IS NOT NULL";
            var version = 0;
            if (await exists.ExecuteScalarAsync(cancellationToken) is true)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = "SELECT coalesce(max(version), 0) FROM prism_studio.schema_info";
                version = Convert.ToInt32(await command.ExecuteScalarAsync(cancellationToken), System.Globalization.CultureInfo.InvariantCulture);
            }

            return version >= needed
                ? HealthCheckResult.Healthy($"schema version {version}")
                : HealthCheckResult.Unhealthy($"The schema prism_studio is at version {version}; this build needs {needed}. Run the migrator.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            return HealthCheckResult.Unhealthy($"PostgreSQL did not answer ({exception.GetType().Name}).");
        }
    }
}
