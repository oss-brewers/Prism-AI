using NpgsqlTypes;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql.Internal;
using Prism.Agents.Tenancy;
using static Prism.Agents.Stores.PostgreSql.Internal.Rows;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>The runs on PostgreSQL (design 02, sections 3, 4.4 and 6). Creation, its session, its input, the idempotency key and the quota on
/// concurrent runs are one function and one round trip (T0); the run is read back in the same batch.</summary>
internal sealed class PostgreSqlRunStore(PostgreSqlDatabase db) : IRunStore
{
    private static readonly string CreateCall = Call("create_run", ["text", "text", "text", "text", "text", "integer", "text", "text", "text", "timestamptz",
        "timestamptz", "text", "text", "text", "text", "text", "text", "integer", "jsonb", "boolean", "text", "text", "integer", "timestamptz", .. MessageTypes]);

    public StoreDescriptor Descriptor => PostgreSqlStores.Descriptor;

    public async ValueTask<RunAdmission> CreateAsync(TenantId tenant, NewRun run, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(run);
        var t = Wire.Tenant(tenant);
        var key = await db.Content.GetSealingKeyAsync(tenant, ct);
        var input = Messages(run.Input, db.Content, key, tenant, run.Session.Value, firstSeq: null);
        return await db.RunAsync(tenant, "run.create", async session =>
        {
            object?[] parameters =
            [
                t, run.Id.Value, run.RootRun?.Value, run.ParentRun?.Value, run.ParentCallId, run.Depth, run.Session.Value, run.SessionDefaults.User?.Value,
                run.SessionDefaults.EntryAgent, Wire.Utc(run.SessionDefaults.CreatedAt), Wire.Utc(run.SessionDefaults.ExpiresAt), run.User?.Value, run.AgentName,
                run.AgentVersion, run.ConfigHash, run.IdempotencyKey, run.RequestHash, run.SettingsVersion, StoreJson.Write(run.Limits), run.DryRun,
                run.TraceParent, Wire.Name(run.Mode), run.ConcurrentRunLimit, Wire.Utc(run.CreatedAt), .. input,
            ];
            await using var batch = session.Batch(
                (CreateCall, parameters),
                ($"SELECT {RunColumns} FROM prism_agents.runs WHERE tenant_id = $1 AND (id = $2 OR ($3::text IS NOT NULL AND idempotency_key = $3)) ORDER BY (id = $2) DESC LIMIT 1",
                    [t, run.Id.Value, Typed(NpgsqlDbType.Text, run.IdempotencyKey)]));
            await using var reader = await session.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            var outcome = reader.GetString(0) switch
            {
                "created" => RunAdmissionOutcome.Created,
                "existing" => RunAdmissionOutcome.Existing,
                "idempotency_conflict" => RunAdmissionOutcome.IdempotencyConflict,
                _ => RunAdmissionOutcome.QuotaExceeded,
            };
            var active = reader.GetInt32(2);
            await reader.NextResultAsync(ct);
            var record = outcome == RunAdmissionOutcome.QuotaExceeded || !await reader.ReadAsync(ct) ? null : await RunAsync(reader, db.Content, ct);
            return new RunAdmission(outcome, record, active);
        }, ct);
    }

    public async ValueTask<RunRecord?> GetAsync(TenantId tenant, RunId run, CancellationToken ct) =>
        await db.RunAsync(tenant, "run.get", async session =>
        {
            await using var batch = session.Command($"SELECT {RunColumns} FROM prism_agents.runs WHERE tenant_id = $1 AND id = $2", Wire.Tenant(tenant), run.Value);
            return await OneAsync(session, batch, ct);
        }, ct);

    public async ValueTask<RunRecord?> FindByIdempotencyKeyAsync(TenantId tenant, string idempotencyKey, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(idempotencyKey);
        return await db.RunAsync(tenant, "run.find_by_key", async session =>
        {
            await using var batch = session.Command($"SELECT {RunColumns} FROM prism_agents.runs WHERE tenant_id = $1 AND idempotency_key = $2", Wire.Tenant(tenant), idempotencyKey);
            return await OneAsync(session, batch, ct);
        }, ct);
    }

    public async ValueTask<Page<RunRecord>> ListAsync(TenantId tenant, RunQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Cursor.Limit(query.Limit);
        var (sql, parameters) = ListStatement(Wire.Tenant(tenant), query, limit);
        return await db.RunAsync(tenant, "run.list", async session =>
        {
            await using var batch = session.Command(sql, [.. parameters]);
            return await PageAsync(session, batch, limit, (r, c) => RunAsync(r, db.Content, c), r => Cursor.Encode(r.CreatedAt, r.Id.Value), ct);
        }, ct);
    }

    /// <summary>The statement of a list, one more row than the page holds: the reviewed query whose plan <c>RunReaderTests</c> checks.</summary>
    internal static (string Sql, List<object?> Parameters) ListStatement(string tenant, RunQuery query, int limit)
    {
        var (where, parameters) = Filter(tenant, query);
        parameters.Add(limit + 1);
        return ($"SELECT {RunColumns} FROM prism_agents.runs WHERE {where} ORDER BY created_at DESC, id DESC LIMIT ${parameters.Count}", parameters);
    }

    public async ValueTask SetHostReferenceAsync(TenantId tenant, RunId run, string hostReference, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrEmpty(hostReference);
        await db.RunAsync(tenant, "run.set_host_reference", async session =>
        {
            await using var batch = session.Command("UPDATE prism_agents.runs SET host_ref = $3 WHERE tenant_id = $1 AND id = $2", Wire.Tenant(tenant), run.Value, hostReference);
            return await session.ExecuteAsync(batch, ct) > 0 ? 0 : throw new InvalidOperationException($"The tenant '{tenant}' has no run '{run}'.");
        }, ct);
    }

    public async ValueTask<bool> ProjectAsync(TenantId tenant, RunId run, RunProjection projection, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(projection);
        var terminal = projection.Status is RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled;
        var end = terminal ? projection.End : null;
        var key = end is null ? null : await db.Content.GetSealingKeyAsync(tenant, ct);
        var (output, outputSha) = Output(db.Content, key, tenant, run.Value, end);
        return await db.RunAsync(tenant, "run.project", async session =>
        {
            const string sql = """
                WITH projected AS (
                    UPDATE prism_agents.runs r SET status = $3, status_at = $4, projected_sequence = $5,
                        started_at = coalesce(r.started_at, CASE WHEN $3 = 'pending' THEN NULL ELSE $4 END),
                        finished_at = CASE WHEN $6 THEN $4 ELSE r.finished_at END,
                        end_reason = CASE WHEN $6 AND r.end_reason IS NULL AND $7::text IS NOT NULL THEN $7 ELSE r.end_reason END,
                        output = CASE WHEN $6 AND r.end_reason IS NULL AND $7::text IS NOT NULL THEN $8 ELSE r.output END,
                        output_sha256 = CASE WHEN $6 AND r.end_reason IS NULL AND $7::text IS NOT NULL THEN $9 ELSE r.output_sha256 END,
                        error = CASE WHEN $6 AND r.end_reason IS NULL AND $7::text IS NOT NULL THEN $10::jsonb ELSE r.error END
                    WHERE r.tenant_id = $1 AND r.id = $2 AND r.projected_sequence < $5 AND r.status NOT IN ('completed', 'failed', 'cancelled')
                    RETURNING 1
                )
                SELECT (SELECT count(*) FROM projected)::integer, EXISTS (SELECT 1 FROM prism_agents.runs WHERE tenant_id = $1 AND id = $2)
                """;
            await using var batch = session.Command(sql, Wire.Tenant(tenant), run.Value, Wire.Name(projection.Status), Wire.Utc(projection.At), projection.Sequence, terminal,
                Typed(NpgsqlDbType.Text, Wire.Name(end?.Reason)), Typed(NpgsqlDbType.Bytea, output), Typed(NpgsqlDbType.Bytea, outputSha),
                Typed(NpgsqlDbType.Text, StoreJson.WriteError(end?.Error)));
            await using var reader = await session.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            return reader.GetInt32(0) > 0 || (reader.GetBoolean(1) ? false : throw new InvalidOperationException($"The tenant '{tenant}' has no run '{run}'."));
        }, ct);
    }

    public async ValueTask DeleteAsync(TenantId tenant, RunId run, CancellationToken ct) =>
        await db.RunAsync(tenant, "run.delete", async session =>
        {
            // The run's steps, calls and context items go with it by their keys; its files are deleted here, since a file may precede its run.
            await using var batch = session.Batch(
                ("DELETE FROM prism_agents.files WHERE tenant_id = $1 AND run_id = $2", [Wire.Tenant(tenant), run.Value]),
                ("DELETE FROM prism_agents.runs WHERE tenant_id = $1 AND id = $2", [Wire.Tenant(tenant), run.Value]));
            return await session.ExecuteAsync(batch, ct);
        }, ct);

    internal static (string Where, List<object?> Parameters) Filter(string tenant, RunQuery query)
    {
        var parameters = new List<object?> { tenant };
        var where = "tenant_id = $1";
        void Add(string condition, object value)
        {
            parameters.Add(value);
            where += " AND " + condition.Replace("@", "$" + parameters.Count, StringComparison.Ordinal);
        }

        if (query.Session is { } s)
        {
            Add("session_id = @", s.Value);
        }

        if (query.Status is { } status)
        {
            Add("status = @", Wire.Name(status));
        }

        if (query.Agent is { } agent)
        {
            Add("agent_name = @", agent);
        }

        if (query.CreatedFrom is { } from)
        {
            Add("created_at >= @", Wire.Utc(from));
        }

        if (query.CreatedBefore is { } before)
        {
            Add("created_at < @", Wire.Utc(before));
        }

        if (query.Cursor is { } cursor)
        {
            var (created, id, _) = Internal.Cursor.Decode(cursor);
            parameters.Add(created.UtcDateTime);
            parameters.Add(id);
            where += $" AND (created_at, id) < (${parameters.Count - 1}, ${parameters.Count})";
        }

        return (where, parameters);
    }

    internal static Task<Page<T>> PageAsync<T>(TenantSession session, Npgsql.NpgsqlBatch batch, int limit, Func<Npgsql.NpgsqlDataReader, T> read, Func<T, string> cursor, CancellationToken ct) =>
        PageAsync(session, batch, limit, (r, _) => ValueTask.FromResult(read(r)), cursor, ct);

    internal static async Task<Page<T>> PageAsync<T>(TenantSession session, Npgsql.NpgsqlBatch batch, int limit, Func<Npgsql.NpgsqlDataReader, CancellationToken, ValueTask<T>> read,
        Func<T, string> cursor, CancellationToken ct)
    {
        var items = new List<T>();
        await using var reader = await session.ReadAsync(batch, ct);
        while (await reader.ReadAsync(ct))
        {
            items.Add(await read(reader, ct));
        }

        if (items.Count <= limit)
        {
            return new Page<T>(items, null);
        }

        items.RemoveAt(limit);
        return new Page<T>(items, cursor(items[^1]));
    }

    private async Task<RunRecord?> OneAsync(TenantSession session, Npgsql.NpgsqlBatch batch, CancellationToken ct)
    {
        await using var reader = await session.ReadAsync(batch, ct);
        return await reader.ReadAsync(ct) ? await RunAsync(reader, db.Content, ct) : null;
    }
}
