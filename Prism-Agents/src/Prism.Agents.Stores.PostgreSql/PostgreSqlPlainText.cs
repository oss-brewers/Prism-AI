using Microsoft.Extensions.Options;
using Npgsql;
using Prism.Agents.Security;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>Names each connection of the PostgreSQL stores that <c>Prism:Agents:Stores:PostgreSql:AllowInsecureTransport</c> lets go without TLS,
/// so that the host's start-up check writes it to the log (design 09, section 11; NFR-SEC-1; WP-9.4, R-16): the application role's, each tenant's
/// own database, and the management role's. A connection whose SSL mode is <c>Disable</c>, <c>Allow</c> or <c>Prefer</c> may be plain text; one
/// that requires TLS is not named, nor is one whose string cannot be read (the options' check refuses it).</summary>
internal sealed class PostgreSqlPlainText(IOptions<PostgreSqlStoreOptions> options) : IPlainTextConnectionSource
{
    private const string Setting = PostgreSqlStoreOptions.SectionName + ":AllowInsecureTransport";

    public IEnumerable<PlainTextConnection> PlainTextConnections()
    {
        var settings = options.Value;
        if (!settings.AllowInsecureTransport)
        {
            yield break;
        }

        var connections = new List<(string What, string? ConnectionString)> { ("The PostgreSQL stores' connection (ConnectionString)", settings.ConnectionString) };
        connections.AddRange((settings.TenantConnectionStrings ?? []).Select(t => ($"The PostgreSQL stores' connection of the tenant '{t.Key}' (TenantConnectionStrings)", (string?)t.Value)));
        connections.Add(("The PostgreSQL stores' management connection (ManagementConnectionString)", settings.ManagementConnectionString));
        connections.AddRange((settings.TenantManagementConnectionStrings ?? []).Select(t =>
            ($"The PostgreSQL stores' management connection of the tenant '{t.Key}' (TenantManagementConnectionStrings)", (string?)t.Value)));
        foreach (var (what, connectionString) in connections)
        {
            if (Address(connectionString) is { } address)
            {
                yield return new PlainTextConnection(what, address, Setting);
            }
        }
    }

    // The server and database of a connection that may be plain text, without its credentials; null for one that requires TLS or cannot be read.
    private static string? Address(string? connectionString)
    {
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            return null;
        }

        try
        {
            var builder = new NpgsqlConnectionStringBuilder(connectionString);
            return builder.SslMode is SslMode.Disable or SslMode.Allow or SslMode.Prefer
                ? $"postgresql://{builder.Host}:{builder.Port}/{builder.Database} (SSL Mode={builder.SslMode})"
                : null;
        }
        catch (ArgumentException)
        {
            return null;
        }
    }
}
