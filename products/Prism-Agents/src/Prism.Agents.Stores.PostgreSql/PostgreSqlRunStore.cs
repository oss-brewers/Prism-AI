using Npgsql;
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
        var admission = await db.RunAsync(tenant, "run.create", async session =>
        {
            object?[] parameters =
            [
                t, run.Id.Value, run.RootRun?.Value, run.ParentRun?.Value, run.ParentCallId, run.Depth, run.Session.Value, run.SessionDefaults.User?.Value,
                run.SessionDefaults.EntryAgent, Wire.Utc(run.SessionDefaults.CreatedAt), Wire.Utc(run.SessionDefaults.ExpiresAt), run.User?.Value, run.AgentName,
                run.AgentVersion, run.ConfigHash, run.IdempotencyKey, run.RequestHash, run.SettingsVersion, StoreJson.Write(run.Limits), run.DryRun,
                run.TraceParent, Wire.Name(run.Mode), run.ConcurrentRunLimit, Wire.Utc(run.CreatedAt), .. input,
            ];
            List<(string Sql, object?[] Parameters)> statements =
            [
                (CreateCall, parameters),
                ($"SELECT {RunColumns} FROM prism_agents.runs WHERE tenant_id = $1 AND (id = $2 OR ($3::text IS NOT NULL AND idempotency_key = $3)) ORDER BY (id = $2) DESC LIMIT 1",
                    [t, run.Id.Value, Typed(NpgsqlDbType.Text, run.IdempotencyKey)]),
            ];

            // A child's reservation from its tree's budget is a conditional write on the root, in the transaction that creates the child (ORC-4).
            if (run.ExpectedTreeVersion is { } expected && run.RootRun is { } root && root != run.Id)
            {
                statements.Insert(0, ("CALL prism_agents.advance_tree($1, $2, $3, $4)", [t, root.Value, expected, run.Id.Value]));
            }

            // One run at a time advances a session (design 07, section 2): the claim of the session, first in the transaction that creates the run,
            // serialises the session's starts and refuses one while another of its runs has not ended (PA423).
            if (run.ExclusiveSession)
            {
                statements.Insert(0, ("CALL prism_agents.claim_session($1, $2, $3, $4)", [t, run.Session.Value, run.Id.Value, Typed(NpgsqlDbType.Text, run.IdempotencyKey)]));
            }

            await using var batch = session.Batch([.. statements]);
            NpgsqlDataReader reader;
            try
            {
                reader = await session.ReadAsync(batch, ct);
            }
            catch (PostgresException e) when (e.SqlState == "PA413")
            {
                return new RunAdmission(RunAdmissionOutcome.TreeChanged, null, 0);
            }
            catch (PostgresException e) when (e.SqlState == "PA423")
            {
                return new RunAdmission(RunAdmissionOutcome.SessionBusy, null, 0);
            }

            await using var _ = reader;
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
        return admission.Outcome == RunAdmissionOutcome.SessionBusy ? admission with { Run = await HolderAsync(tenant, run.Session, run.Id, ct) } : admission;
    }

    // The run that holds a session, read after a refused claim in a transaction of its own (the refusal ended the creating one); none when it
    // has ended meanwhile.
    private async ValueTask<RunRecord?> HolderAsync(TenantId tenant, SessionId session, RunId self, CancellationToken ct) =>
        await db.RunAsync(tenant, "run.session_holder", async s =>
        {
            await using var batch = s.Command(
                $"SELECT {RunColumns} FROM prism_agents.runs WHERE tenant_id = $1 AND session_id = $2 AND id <> $3 AND status NOT IN ('completed', 'failed', 'cancelled') " +
                "ORDER BY created_at, id LIMIT 1", Wire.Tenant(tenant), session.Value, self.Value);
            return await OneAsync(s, batch, ct);
        }, ct);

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
            object?[] parameters = [Wire.Tenant(tenant), run.Value, Wire.Name(projection.Status), Wire.Utc(projection.At), projection.Sequence, terminal,
                Typed(NpgsqlDbType.Text, Wire.Name(end?.Reason)), Typed(NpgsqlDbType.Bytea, output), Typed(NpgsqlDbType.Bytea, outputSha),
                Typed(NpgsqlDbType.Text, StoreJson.WriteError(end?.Error))];

            // A run that ends while a step waits (an expiry, a cancellation, a limit) keeps no exact content: in the transaction that ends it, what a
            // resumed step would have needed exactly is replaced by its redacted form, as a step's commit does for its step (WP-9.4, R-20).
            var swap = terminal && db.Content.Redacts && !db.Content.AllowLossyResume;
            await using var batch = swap
                ? session.Batch((sql, parameters), (SwapEndedResponses, [Wire.Tenant(tenant), run.Value]), (SwapEndedArguments, [Wire.Tenant(tenant), run.Value]))
                : session.Command(sql, parameters);
            await using var reader = await session.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            var written = reader.GetInt32(0) > 0 || (reader.GetBoolean(1) ? false : throw new InvalidOperationException($"The tenant '{tenant}' has no run '{run}'."));
            while (await reader.NextResultAsync(ct))
            {
            }

            return written;
        }, ct);
    }

    // The swaps of a run that has ended, whatever the state of its steps: no step of it resumes.
    private const string SwapEndedResponses = """
        UPDATE prism_agents.run_steps s SET response = s.response_redacted, response_redacted = NULL
        WHERE s.tenant_id = $1 AND s.run_id = $2 AND s.response_redacted IS NOT NULL
            AND EXISTS (SELECT 1 FROM prism_agents.runs r WHERE r.tenant_id = $1 AND r.id = $2 AND r.status IN ('completed', 'failed', 'cancelled'))
        """;

    private const string SwapEndedArguments = """
        UPDATE prism_agents.run_tool_calls c SET arguments = coalesce(c.arguments_redacted, c.arguments),
            effective_arguments = coalesce(c.effective_arguments_redacted, c.effective_arguments), arguments_redacted = NULL, effective_arguments_redacted = NULL
        WHERE c.tenant_id = $1 AND c.run_id = $2 AND (c.arguments_redacted IS NOT NULL OR c.effective_arguments_redacted IS NOT NULL)
            AND EXISTS (SELECT 1 FROM prism_agents.runs r WHERE r.tenant_id = $1 AND r.id = $2 AND r.status IN ('completed', 'failed', 'cancelled'))
        """;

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

        if (query.RootRun is { } rootRun)
        {
            Add("root_run_id = @", rootRun.Value);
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
