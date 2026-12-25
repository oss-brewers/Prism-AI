using System.Text.Json;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Tenancy;

namespace Prism.Studio.Stores.PostgreSql;

/// <summary>The job queue on <c>prism_studio.jobs</c> (L11, section 3). Enqueuing is in the caller's scope, so a job belongs to the
/// caller's workspace; leasing sees every workspace, takes ready jobs and jobs whose lease ran out, and is fair: at most one job of each fair key
/// in a round before a second.</summary>
public sealed class PostgreSqlJobQueue(StudioDataSource source, TimeProvider time) : IJobQueue
{
    /// <inheritdoc />
    public async ValueTask<Guid> EnqueueAsync(JobRequest job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var id = Guid.CreateVersion7(time.GetUtcNow());
        var now = time.GetUtcNow();
        await using var tx = await source.BeginAsync(ct);
        await using (var insert = tx.Command("""
            INSERT INTO prism_studio.jobs (id, workspace_id, queue, kind, payload, fair_key, available_at, trace_parent, created_at)
            VALUES (@id, @workspace, @queue, @kind, @payload, @fair, @available, @trace, @now)
            """))
        {
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("workspace", (object?)WorkspaceScope.CurrentWorkspace?.Value ?? DBNull.Value);
            insert.Parameters.AddWithValue("queue", job.Queue);
            insert.Parameters.AddWithValue("kind", job.Kind);
            insert.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, job.Payload.GetRawText());
            insert.Parameters.AddWithValue("fair", (object?)job.FairKey ?? DBNull.Value);
            insert.Parameters.AddWithValue("available", job.AvailableAt ?? now);
            insert.Parameters.AddWithValue("trace", (object?)job.TraceParent ?? DBNull.Value);
            insert.Parameters.AddWithValue("now", now);
            await insert.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return id;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<LeasedJob>> LeaseAsync(string queue, string worker, int limit, TimeSpan leaseFor, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queue);
        ArgumentException.ThrowIfNullOrWhiteSpace(worker);
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);
        var now = time.GetUtcNow();
        var until = now + leaseFor;
        await using var tx = await source.BeginInfrastructureAsync(ct);
        // Candidates are locked (SKIP LOCKED, so that workers never wait on each other), ranked so that each fair key's oldest job comes
        // before any key's second, and the first `limit` are leased. The other candidates' locks end with the transaction.
        await using var command = tx.Command("""
            WITH candidates AS (
                SELECT id, workspace_id, fair_key, available_at
                  FROM prism_studio.jobs
                 WHERE queue = @queue
                   AND ((state = 'ready' AND available_at <= @now) OR (state = 'leased' AND lease_until < @now))
                 ORDER BY available_at
                 LIMIT @window
                   FOR UPDATE SKIP LOCKED),
            ranked AS (
                SELECT id, row_number() OVER (PARTITION BY coalesce(fair_key, workspace_id, '') ORDER BY available_at) AS round, available_at
                  FROM candidates),
            chosen AS (
                SELECT id FROM ranked ORDER BY round, available_at LIMIT @limit)
            UPDATE prism_studio.jobs j
               SET state = 'leased', leased_by = @worker, lease_until = @until, attempts = j.attempts + 1
              FROM chosen
             WHERE j.id = chosen.id
            RETURNING j.id, j.workspace_id, j.queue, j.kind, j.payload::text, j.attempts, j.trace_parent, j.lease_until
            """);
        command.Parameters.AddWithValue("queue", queue);
        command.Parameters.AddWithValue("now", now);
        command.Parameters.AddWithValue("window", limit * 20);
        command.Parameters.AddWithValue("limit", limit);
        command.Parameters.AddWithValue("worker", worker);
        command.Parameters.AddWithValue("until", until);
        var leased = new List<LeasedJob>();
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var payload = JsonElement.Parse(reader.GetString(4));
                leased.Add(new LeasedJob(reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetString(1), reader.GetString(2), reader.GetString(3),
                    payload, reader.GetInt32(5), reader.IsDBNull(6) ? null : reader.GetString(6), reader.GetFieldValue<DateTimeOffset>(7)));
            }
        }

        await tx.CommitAsync(ct);
        return leased;
    }

    /// <inheritdoc />
    public ValueTask<bool> RenewAsync(Guid job, string worker, TimeSpan leaseFor, CancellationToken ct) =>
        ChangeAsync("UPDATE prism_studio.jobs SET lease_until = @until WHERE id = @id AND leased_by = @worker AND state = 'leased'",
            job, worker, c => c.Parameters.AddWithValue("until", time.GetUtcNow() + leaseFor), ct);

    /// <inheritdoc />
    public ValueTask<bool> CompleteAsync(Guid job, string worker, CancellationToken ct) =>
        ChangeAsync("UPDATE prism_studio.jobs SET state = 'done', lease_until = NULL WHERE id = @id AND leased_by = @worker AND state = 'leased'",
            job, worker, _ => { }, ct);

    /// <inheritdoc />
    public ValueTask<bool> FailAsync(Guid job, string worker, DateTimeOffset? retryAt, CancellationToken ct) =>
        retryAt is { } at
            ? ChangeAsync("UPDATE prism_studio.jobs SET state = 'ready', leased_by = NULL, lease_until = NULL, available_at = @at WHERE id = @id AND leased_by = @worker AND state = 'leased'",
                job, worker, c => c.Parameters.AddWithValue("at", at), ct)
            : ChangeAsync("UPDATE prism_studio.jobs SET state = 'dead', lease_until = NULL WHERE id = @id AND leased_by = @worker AND state = 'leased'",
                job, worker, _ => { }, ct);

    private async ValueTask<bool> ChangeAsync(string sql, Guid job, string worker, Action<NpgsqlCommand> bind, CancellationToken ct)
    {
        await using var tx = await source.BeginInfrastructureAsync(ct);
        int rows;
        await using (var command = tx.Command(sql))
        {
            command.Parameters.AddWithValue("id", job);
            command.Parameters.AddWithValue("worker", worker);
            bind(command);
            rows = await command.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return rows == 1;
    }
}

/// <summary>Leases on <c>prism_studio.leases</c>: taken when free or run out, renewed by their holder, never taken from a live holder.</summary>
public sealed class PostgreSqlLeaseStore(StudioDataSource source, TimeProvider time) : ILeaseStore
{
    /// <inheritdoc />
    public async ValueTask<bool> TryAcquireAsync(string name, string holder, TimeSpan duration, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(holder);
        var now = time.GetUtcNow();
        await using var tx = await source.BeginInfrastructureAsync(ct);
        int rows;
        await using (var command = tx.Command("""
            INSERT INTO prism_studio.leases (name, holder, until) VALUES (@name, @holder, @until)
            ON CONFLICT (name) DO UPDATE SET holder = EXCLUDED.holder, until = EXCLUDED.until
             WHERE prism_studio.leases.until < @now OR prism_studio.leases.holder = EXCLUDED.holder
            """))
        {
            command.Parameters.AddWithValue("name", name);
            command.Parameters.AddWithValue("holder", holder);
            command.Parameters.AddWithValue("until", now + duration);
            command.Parameters.AddWithValue("now", now);
            rows = await command.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return rows == 1;
    }

    /// <inheritdoc />
    public async ValueTask ReleaseAsync(string name, string holder, CancellationToken ct)
    {
        await using var tx = await source.BeginInfrastructureAsync(ct);
        await using (var command = tx.Command("DELETE FROM prism_studio.leases WHERE name = @name AND holder = @holder"))
        {
            command.Parameters.AddWithValue("name", name);
            command.Parameters.AddWithValue("holder", holder);
            await command.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }
}
