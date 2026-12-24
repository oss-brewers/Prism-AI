using System.Runtime.CompilerServices;
using NpgsqlTypes;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql.Internal;
using Prism.Agents.Tenancy;
using static Prism.Agents.Stores.PostgreSql.Internal.Rows;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>The sessions and their messages on PostgreSQL (design 02, section 4.3). An append is conditional on the session's next sequence, in one
/// function; a session is created or read in one batch.</summary>
internal sealed class PostgreSqlSessionStore(PostgreSqlDatabase db) : ISessionStore
{
    private static readonly string AppendCall = Call("append_messages", ["text", "text", "bigint", .. MessageTypes]);

    public StoreDescriptor Descriptor => PostgreSqlStores.Descriptor;

    public async ValueTask<SessionRecord> GetOrCreateAsync(TenantId tenant, SessionId session, NewSession defaults, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(defaults);
        var t = Wire.Tenant(tenant);
        return await db.RunAsync(tenant, "session.get_or_create", async s =>
        {
            await using var batch = s.Batch(
                ("""
                 INSERT INTO prism_agents.sessions (tenant_id, id, user_id, entry_agent, active_agent, next_seq, created_at, updated_at, expires_at)
                 VALUES ($1, $2, $3, $4, $4, 0, $5, $5, $6) ON CONFLICT (tenant_id, id) DO NOTHING
                 """, [t, session.Value, Typed(NpgsqlDbType.Text, defaults.User?.Value), defaults.EntryAgent, Wire.Utc(defaults.CreatedAt),
                    Typed(NpgsqlDbType.TimestampTz, Wire.Utc(defaults.ExpiresAt))]),
                ($"SELECT {SessionColumns} FROM prism_agents.sessions WHERE tenant_id = $1 AND id = $2", [t, session.Value]));
            await using var reader = await s.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            return await SessionAsync(reader, db.Content, ct);
        }, ct);
    }

    public async ValueTask<SessionRecord?> GetAsync(TenantId tenant, SessionId session, CancellationToken ct) =>
        await db.RunAsync(tenant, "session.get", async s =>
        {
            await using var batch = s.Command($"SELECT {SessionColumns} FROM prism_agents.sessions WHERE tenant_id = $1 AND id = $2", Wire.Tenant(tenant), session.Value);
            await using var reader = await s.ReadAsync(batch, ct);
            return await reader.ReadAsync(ct) ? await SessionAsync(reader, db.Content, ct) : null;
        }, ct);

    public async ValueTask<SessionAppendResult> AppendAsync(TenantId tenant, SessionId session, long expectedNextSeq, IReadOnlyList<NewMessage> messages, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(messages);
        var key = await db.Content.GetSealingKeyAsync(tenant, ct);
        var content = Messages(messages, db.Content, key, tenant, session.Value, expectedNextSeq);
        return await db.RunAsync(tenant, "session.append", async s =>
        {
            await using var batch = s.Command(AppendCall, [Wire.Tenant(tenant), session.Value, expectedNextSeq, .. content]);
            await using var reader = await s.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            return new SessionAppendResult(reader.GetBoolean(0), reader.GetInt64(1));
        }, ct);
    }

    public async IAsyncEnumerable<StoredMessage> ReadMessagesAsync(TenantId tenant, SessionId session, MessageRange range, [EnumeratorCancellation] CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(range);
        var messages = await db.RunAsync(tenant, "session.read_messages", async s =>
        {
            await using var batch = s.Command(
                $"SELECT {MessageColumns} FROM prism_agents.session_messages WHERE tenant_id = $1 AND session_id = $2 AND seq >= $3 AND ($4::bigint IS NULL OR seq < $4) ORDER BY seq",
                Wire.Tenant(tenant), session.Value, range.FromSeq, Typed(NpgsqlDbType.Bigint, range.ToSeq));
            var list = new List<StoredMessage>();
            await using var reader = await s.ReadAsync(batch, ct);
            while (await reader.ReadAsync(ct))
            {
                list.Add(await MessageAsync(reader, db.Content, ct));
            }

            return list;
        }, ct);
        foreach (var message in messages)
        {
            ct.ThrowIfCancellationRequested();
            yield return message;
        }
    }

    public async ValueTask<Page<SessionRecord>> ListAsync(TenantId tenant, SessionQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Cursor.Limit(query.Limit);
        var parameters = new List<object?> { Wire.Tenant(tenant) };
        var where = "tenant_id = $1";
        if (query.User is { } user)
        {
            parameters.Add(user.Value);
            where += $" AND user_id = ${parameters.Count}";
        }

        if (query.Cursor is { } cursor)
        {
            var (created, id, _) = Cursor.Decode(cursor);
            parameters.Add(created.UtcDateTime);
            parameters.Add(id);
            where += $" AND (created_at, id) < (${parameters.Count - 1}, ${parameters.Count})";
        }

        parameters.Add(limit + 1);
        return await db.RunAsync(tenant, "session.list", async s =>
        {
            await using var batch = s.Command($"SELECT {SessionColumns} FROM prism_agents.sessions WHERE {where} ORDER BY created_at DESC, id DESC LIMIT ${parameters.Count}", [.. parameters]);
            return await PostgreSqlRunStore.PageAsync(s, batch, limit, (r, c) => SessionAsync(r, db.Content, c), r => Cursor.Encode(r.CreatedAt, r.Id.Value), ct);
        }, ct);
    }

    public async ValueTask DeleteAsync(TenantId tenant, SessionId session, CancellationToken ct) =>
        await db.RunAsync(tenant, "session.delete", async s =>
        {
            // The session's messages and runs go with it by their keys, and the runs' journals with them; the files are deleted here (MEM-6).
            var t = Wire.Tenant(tenant);
            await using var batch = s.Batch(
                ("""
                 DELETE FROM prism_agents.files f WHERE f.tenant_id = $1
                     AND (f.session_id = $2 OR f.run_id IN (SELECT r.id FROM prism_agents.runs r WHERE r.tenant_id = $1 AND r.session_id = $2))
                 """, [t, session.Value]),
                ("DELETE FROM prism_agents.sessions WHERE tenant_id = $1 AND id = $2", [t, session.Value]));
            return await s.ExecuteAsync(batch, ct);
        }, ct);
}
