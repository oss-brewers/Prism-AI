using Npgsql;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>An agent version the stores have seen, with the runs that have not ended on it.</summary>
/// <param name="Agent">The agent's name.</param>
/// <param name="Version">The version.</param>
/// <param name="ConfigHash">The configuration hash of the version.</param>
/// <param name="FirstSeenAt">When a host first recorded it.</param>
/// <param name="LastSeenAt">When a host last recorded it.</param>
/// <param name="RunsInFlight">The runs of every tenant on it that have not ended: pending, running, waiting or suspended.</param>
public sealed record AgentVersionInFlight(string Agent, string Version, string ConfigHash, DateTimeOffset FirstSeenAt, DateTimeOffset LastSeenAt, long RunsInFlight);

/// <summary>The agent versions in the stores, across tenants, for <c>prism-agents agents list</c> (STA-16; design 11, section 10; WP-8.5): every
/// version that <c>agent_versions</c> holds, and how many runs of every tenant have not ended on each, so that an operator knows which versions a
/// new build must still be able to resume. It reads under the owner role with the system scope, as the audit purge does, and returns no tenant
/// and no content.</summary>
public static class PostgreSqlAgentVersionReport
{
    /// <summary>Lists the versions, by agent and then by when each was first seen.</summary>
    /// <param name="ownerConnectionString">An owner's connection string: a superuser, or a login that is a member of <c>prism_agents_owner</c>.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The versions.</returns>
    /// <exception cref="AgentConfigurationException">The connection string asks for no TLS with verification of the server.</exception>
    public static Task<IReadOnlyList<AgentVersionInFlight>> ListAsync(string ownerConnectionString, CancellationToken ct) => ListAsync(ownerConnectionString, false, ct);

    /// <summary>Lists the versions over a connection that may be plain text when allowed (WP-9.4, R-15).</summary>
    /// <param name="ownerConnectionString">An owner's connection string: a superuser, or a login that is a member of <c>prism_agents_owner</c>.</param>
    /// <param name="allowInsecureTransport">Permits a connection that does not ask for TLS with verification of the server, for a database on the
    /// same host only.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The versions.</returns>
    /// <exception cref="AgentConfigurationException">The connection string asks for no TLS with verification of the server, and plain text is not allowed.</exception>
    public static async Task<IReadOnlyList<AgentVersionInFlight>> ListAsync(string ownerConnectionString, bool allowInsecureTransport, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerConnectionString);
        PostgreSqlStoreOptionsValidator.RequireTls(MigrationRunner.OwnerConnection, ownerConnectionString, allowInsecureTransport, MigrationRunner.OwnerOptIn);
        await using var connection = new NpgsqlConnection(ownerConnectionString);
        await connection.OpenAsync(ct);
        await using var transaction = await connection.BeginTransactionAsync(ct);
        await using (var role = new NpgsqlCommand("SET LOCAL ROLE prism_agents_owner; SELECT set_config('prism.scope', 'system', true)", connection, transaction))
        {
            await role.ExecuteNonQueryAsync(ct);
        }

        await using var list = new NpgsqlCommand("""
            SELECT v.agent_name, v.version, v.config_hash, v.first_seen_at, v.last_seen_at,
                   (SELECT count(*) FROM prism_agents.runs r
                     WHERE r.agent_name = v.agent_name AND r.agent_version = v.version
                       AND r.status IN ('pending', 'running', 'waiting_for_approval', 'waiting_for_input', 'suspended'))
            FROM prism_agents.agent_versions v
            ORDER BY v.agent_name, v.first_seen_at, v.version
            """, connection, transaction);
        var versions = new List<AgentVersionInFlight>();
        await using (var reader = await list.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                versions.Add(new AgentVersionInFlight(reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetFieldValue<DateTimeOffset>(3),
                    reader.GetFieldValue<DateTimeOffset>(4), reader.GetInt64(5)));
            }
        }

        await transaction.CommitAsync(ct);
        return versions;
    }
}
