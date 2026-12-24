using System.Text.Json;
using Npgsql;
using Prism.Agents.Stores.PostgreSql.Internal;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>The versions of agents that were seen, on PostgreSQL (design 02, section 4.2; AGT-16): the one table no tenant owns, in the shared
/// database. A version is inserted when it is new; otherwise only its <c>last_seen_at</c> moves forward, which is the one column the runtime role may
/// update. The definition is kept as the text it was hashed from.</summary>
internal sealed class PostgreSqlAgentVersionStore(PostgreSqlDatabase db) : IAgentVersionStore
{
    private const string Columns = "agent_name, version, config_hash, definition::text, first_seen_at, last_seen_at";

    public async ValueTask<AgentVersionRecord> RecordAsync(AgentVersionRecord version, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(version);
        return await db.RunNoTenantAsync("agent_version.record", async s =>
        {
            await using var batch = s.Command($"""
                INSERT INTO prism_agents.agent_versions AS v (agent_name, version, config_hash, definition, first_seen_at, last_seen_at)
                VALUES ($1, $2, $3, $4::json, $5, $6)
                ON CONFLICT (agent_name, version) DO UPDATE SET last_seen_at = greatest(v.last_seen_at, EXCLUDED.last_seen_at)
                RETURNING {Columns}
                """, version.AgentName, version.Version, version.ConfigHash, version.Definition.GetRawText(), Wire.Utc(version.FirstSeenAt), Wire.Utc(version.LastSeenAt));
            await using var reader = await s.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            return Read(reader);
        }, ct);
    }

    public async ValueTask<AgentVersionRecord?> GetAsync(string agentName, string version, CancellationToken ct) =>
        await db.RunNoTenantAsync("agent_version.get", async s =>
        {
            await using var batch = s.Command($"SELECT {Columns} FROM prism_agents.agent_versions WHERE agent_name = $1 AND version = $2", agentName, version);
            await using var reader = await s.ReadAsync(batch, ct);
            return await reader.ReadAsync(ct) ? Read(reader) : null;
        }, ct);

    public async ValueTask<IReadOnlyList<AgentVersionRecord>> ListAsync(string agentName, CancellationToken ct) =>
        await db.RunNoTenantAsync<IReadOnlyList<AgentVersionRecord>>("agent_version.list", async s =>
        {
            await using var batch = s.Command($"SELECT {Columns} FROM prism_agents.agent_versions WHERE agent_name = $1 ORDER BY first_seen_at, version", agentName);
            var list = new List<AgentVersionRecord>();
            await using var reader = await s.ReadAsync(batch, ct);
            while (await reader.ReadAsync(ct))
            {
                list.Add(Read(reader));
            }

            return list;
        }, ct);

    private static AgentVersionRecord Read(NpgsqlDataReader r)
    {
        using var definition = JsonDocument.Parse(r.GetString(3));
        return new AgentVersionRecord
        {
            AgentName = r.GetString(0),
            Version = r.GetString(1),
            ConfigHash = r.GetString(2),
            Definition = definition.RootElement.Clone(),
            FirstSeenAt = Wire.At(r.GetDateTime(4)),
            LastSeenAt = Wire.At(r.GetDateTime(5)),
        };
    }
}
