using Npgsql;
using NpgsqlTypes;
using Prism.Agents.Storage;
using Prism.Agents.Stores.PostgreSql.Internal;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Stores.PostgreSql;

/// <summary>What a tenant's life needs of the PostgreSQL stores (design 02, sections 4.9 and 10; WP-3.10): the expired runs, sessions and files of a
/// tenant, a user's runs, the erasure of a tenant's rows by <c>prism_agents.erase_tenant</c>, and the operations that must finish after a restart.
/// Every statement runs in the tenant's own session; nothing here reads across tenants.</summary>
internal sealed class PostgreSqlTenantDataStore(PostgreSqlDatabase db) : ITenantDataStore
{
    private const string OperationColumns = "tenant_id, id, kind, state, target, progress::text, requested_by, requested_at, not_before, deadline, completed_at, error::text";

    public StoreDescriptor Descriptor => PostgreSqlStores.Descriptor;

    public async ValueTask<IReadOnlyList<RunId>> ListExpiredRunsAsync(TenantId tenant, DateTimeOffset endedBefore, int limit, CancellationToken ct) =>
        await IdsAsync(tenant, "data.expired_runs", """
            SELECT r.id FROM prism_agents.runs r
            WHERE r.tenant_id = $1 AND r.root_run_id = r.id AND r.status IN ('completed', 'failed', 'cancelled') AND r.finished_at < $2
              AND NOT EXISTS (SELECT 1 FROM prism_agents.runs c WHERE c.tenant_id = r.tenant_id AND c.root_run_id = r.id
                              AND c.status NOT IN ('completed', 'failed', 'cancelled'))
            ORDER BY r.finished_at, r.id LIMIT $3
            """, id => new RunId(id), [Wire.Tenant(tenant), Wire.Utc(endedBefore), Limit(limit)], ct);

    public async ValueTask<IReadOnlyList<SessionId>> ListExpiredSessionsAsync(TenantId tenant, DateTimeOffset now, int limit, CancellationToken ct) =>
        await IdsAsync(tenant, "data.expired_sessions", """
            SELECT s.id FROM prism_agents.sessions s
            WHERE s.tenant_id = $1 AND s.expires_at <= $2
              AND NOT EXISTS (SELECT 1 FROM prism_agents.runs r WHERE r.tenant_id = s.tenant_id AND r.session_id = s.id
                              AND r.status NOT IN ('completed', 'failed', 'cancelled'))
            ORDER BY s.expires_at, s.id LIMIT $3
            """, id => new SessionId(id), [Wire.Tenant(tenant), Wire.Utc(now), Limit(limit)], ct);

    public async ValueTask<IReadOnlyList<FileId>> ListExpiredFilesAsync(TenantId tenant, DateTimeOffset now, DateTimeOffset unfinishedBefore, int limit, CancellationToken ct) =>
        await IdsAsync(tenant, "data.expired_files", """
            SELECT f.id FROM prism_agents.files f
            WHERE f.tenant_id = $1 AND (f.expires_at <= $2 OR (f.state = 'writing' AND f.created_at < $3))
            ORDER BY f.created_at, f.id LIMIT $4
            """, id => new FileId(id), [Wire.Tenant(tenant), Wire.Utc(now), Wire.Utc(unfinishedBefore), Limit(limit)], ct);

    public async ValueTask<IReadOnlyList<RunId>> ListRunsOfUserAsync(TenantId tenant, UserId user, int limit, CancellationToken ct) =>
        await IdsAsync(tenant, "data.user_runs", "SELECT r.id FROM prism_agents.runs r WHERE r.tenant_id = $1 AND r.user_id = $2 ORDER BY r.created_at, r.id LIMIT $3",
            id => new RunId(id), [Wire.Tenant(tenant), user.Value, Limit(limit)], ct);

    public async ValueTask<long> EraseTenantAsync(TenantId tenant, CancellationToken ct) =>
        await db.RunAsync(tenant, "data.erase_tenant", async s =>
        {
            await using var batch = s.Command("SELECT prism_agents.erase_tenant($1)", Wire.Tenant(tenant));
            await using var reader = await s.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            return reader.GetInt64(0);
        }, ct);

    public async ValueTask<OperationRecord> CreateOperationAsync(TenantId tenant, NewOperation operation, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(operation);
        var completed = operation.State is OperationState.Completed or OperationState.Withdrawn ? Wire.Utc(operation.RequestedAt) : (object)DBNull.Value;
        return await db.RunAsync(tenant, "data.create_operation", async s =>
        {
            await using var batch = s.Batch(
                ("""
                 INSERT INTO prism_agents.operations (tenant_id, id, kind, state, target, progress, requested_by, requested_at, not_before, deadline, completed_at)
                 VALUES ($1, $2, $3, $4, $5, $6::jsonb, $7, $8, $9, $10, $11) ON CONFLICT (tenant_id, id) DO NOTHING
                 """,
                    [Wire.Tenant(tenant), operation.Id.Value, Wire.Name(operation.Kind), Wire.Name(operation.State), Rows.Typed(NpgsqlDbType.Text, operation.Target),
                        StoreJson.Write(operation.Progress ?? new Dictionary<string, string>()), operation.RequestedBy, Wire.Utc(operation.RequestedAt),
                        Rows.Typed(NpgsqlDbType.TimestampTz, operation.NotBefore is { } nb ? Wire.Utc(nb) : null),
                        Rows.Typed(NpgsqlDbType.TimestampTz, operation.Deadline is { } dl ? Wire.Utc(dl) : null), completed]),
                ($"SELECT {OperationColumns} FROM prism_agents.operations WHERE tenant_id = $1 AND id = $2", [Wire.Tenant(tenant), operation.Id.Value]));
            await using var reader = await s.ReadAsync(batch, ct);
            await reader.ReadAsync(ct);
            return Operation(reader);
        }, ct);
    }

    public async ValueTask<OperationRecord?> GetOperationAsync(TenantId tenant, OperationId operation, CancellationToken ct) =>
        await db.RunAsync(tenant, "data.get_operation", async s =>
        {
            await using var batch = s.Command($"SELECT {OperationColumns} FROM prism_agents.operations WHERE tenant_id = $1 AND id = $2", Wire.Tenant(tenant), operation.Value);
            await using var reader = await s.ReadAsync(batch, ct);
            return await reader.ReadAsync(ct) ? Operation(reader) : null;
        }, ct);

    public async ValueTask<IReadOnlyList<OperationRecord>> ListOperationsAsync(TenantId tenant, CancellationToken ct) =>
        await db.RunAsync(tenant, "data.list_operations", async s =>
        {
            await using var batch = s.Command($"SELECT {OperationColumns} FROM prism_agents.operations WHERE tenant_id = $1 ORDER BY requested_at DESC, id DESC", Wire.Tenant(tenant));
            await using var reader = await s.ReadAsync(batch, ct);
            var list = new List<OperationRecord>();
            while (await reader.ReadAsync(ct))
            {
                list.Add(Operation(reader));
            }

            return (IReadOnlyList<OperationRecord>)list;
        }, ct);

    public async ValueTask<bool> UpdateOperationAsync(TenantId tenant, OperationId operation, OperationState expected, OperationUpdate update, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(update);
        return await db.RunAsync(tenant, "data.update_operation", async s =>
        {
            await using var batch = s.Command("""
                UPDATE prism_agents.operations SET state = $4, progress = coalesce($5::jsonb, progress), completed_at = coalesce($6, completed_at),
                    error = CASE WHEN $7::text IS NULL THEN NULL ELSE to_jsonb($7::text) END
                WHERE tenant_id = $1 AND id = $2 AND state = $3
                """, Wire.Tenant(tenant), operation.Value, Wire.Name(expected), Wire.Name(update.State),
                Rows.Typed(NpgsqlDbType.Text, update.Progress is { } progress ? StoreJson.Write(progress) : null),
                Rows.Typed(NpgsqlDbType.TimestampTz, update.CompletedAt is { } at ? Wire.Utc(at) : null), Rows.Typed(NpgsqlDbType.Text, update.Error));
            return await s.ExecuteAsync(batch, ct) > 0;
        }, ct);
    }

    private static int Limit(int limit)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        return limit;
    }

    private async ValueTask<IReadOnlyList<T>> IdsAsync<T>(TenantId tenant, string operation, string sql, Func<string, T> make, object?[] parameters, CancellationToken ct) =>
        await db.RunAsync(tenant, operation, async s =>
        {
            await using var batch = s.Command(sql, parameters);
            await using var reader = await s.ReadAsync(batch, ct);
            var list = new List<T>();
            while (await reader.ReadAsync(ct))
            {
                list.Add(make(reader.GetString(0)));
            }

            return (IReadOnlyList<T>)list;
        }, ct);

    private static OperationRecord Operation(NpgsqlDataReader r) => new()
    {
        Tenant = new TenantId(r.GetString(0)),
        Id = new OperationId(r.GetString(1)),
        Kind = Wire.Parse<OperationKind>(r.GetString(2)),
        State = Wire.Parse<OperationState>(r.GetString(3)),
        Target = r.IsDBNull(4) ? null : r.GetString(4),
        Progress = r.IsDBNull(5) ? new Dictionary<string, string>(StringComparer.Ordinal) : StoreJson.ReadDetails(r.GetString(5)),
        RequestedBy = r.GetString(6),
        RequestedAt = Wire.At(r.GetDateTime(7)),
        NotBefore = r.IsDBNull(8) ? null : Wire.At(r.GetDateTime(8)),
        Deadline = r.IsDBNull(9) ? null : Wire.At(r.GetDateTime(9)),
        CompletedAt = r.IsDBNull(10) ? null : Wire.At(r.GetDateTime(10)),
        Error = r.IsDBNull(11) ? null : StoreJson.Read<string>(r.GetString(11)),
    };
}

/// <summary>The deployment lock over PostgreSQL (design 02, section 10): a session advisory lock in the shared database, on a connection held while
/// the lock is held, so that the database releases it when the process holding it goes.</summary>
internal sealed class PostgreSqlDeploymentLock(PostgreSqlDatabase db) : Hosting.IDeploymentLock
{
    public async ValueTask<IAsyncDisposable?> TryAcquireAsync(string name, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        NpgsqlConnection? connection = null;
        try
        {
            connection = await PostgreSqlDatabase.AsNpgsql(db.Connections.SharedDatabase).OpenConnectionAsync(ct);
            await using var command = new NpgsqlCommand("SELECT pg_try_advisory_lock(hashtextextended($1, 0))", connection) { CommandTimeout = db.TimeoutSeconds };
            command.Parameters.Add(new NpgsqlParameter { Value = name });
            if (await command.ExecuteScalarAsync(ct) is true)
            {
                var held = new Held(connection, name, db.TimeoutSeconds);
                connection = null;
                return held;
            }

            return null;
        }
        catch (Exception exception) when (exception is NpgsqlException or TimeoutException or System.Net.Sockets.SocketException)
        {
            throw PostgreSqlDatabase.Map(exception);
        }
        finally
        {
            if (connection is not null)
            {
                await connection.DisposeAsync();
            }
        }
    }

    private sealed class Held(NpgsqlConnection connection, string name, int timeout) : IAsyncDisposable
    {
        private int _released;

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _released, 1) != 0)
            {
                return;
            }

            try
            {
                await using var command = new NpgsqlCommand("SELECT pg_advisory_unlock(hashtextextended($1, 0))", connection) { CommandTimeout = timeout };
                command.Parameters.Add(new NpgsqlParameter { Value = name });
                await command.ExecuteScalarAsync();
            }
            catch (NpgsqlException)
            {
                // The connection is going: the database releases a session lock with it.
            }
            finally
            {
                await connection.DisposeAsync();
            }
        }
    }
}
