using System.Runtime.CompilerServices;
using System.Text.Json;
using Npgsql;
using PrismRag.Abstractions.Errors;
using PrismRag.Abstractions.Messaging;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Plugins.Queue.Postgres;

/// <summary>
/// A job queue in the table <c>jobs</c> (design document 02, section 8.2). Leasing locks with <c>SKIP LOCKED</c>, so
/// any number of workers lease at once without taking a job twice. It shares capacity between fair-share keys by
/// the jobs each key has leased: the key with the fewest goes next, then priority, then age. Enqueuing notifies
/// the queue's waiting workers. Times come from the <see cref="TimeProvider"/>, so that tests control them.
/// </summary>
internal sealed class PostgresJobQueue(QueueDatabase database, TimeProvider timeProvider) : IJobQueue, IDeadLetterQueue
{
    private static readonly JsonSerializerOptions _json = new(JsonSerializerDefaults.Web);

    private const string Enqueue = $"""
        WITH inserted AS (
            INSERT INTO jobs (queue, job_id, job_type, payload, workspace_id, fair_key, priority, dedup_key, status, available_at, max_attempts, enqueued_at)
            VALUES (@queue, @job_id, @job_type, @payload::jsonb, @workspace_id, @fair_key, @priority, @dedup_key, 'ready', @available_at, @max_attempts, @now)
            ON CONFLICT (queue, dedup_key) WHERE dedup_key IS NOT NULL DO NOTHING
            RETURNING id)
        SELECT pg_notify('{QueueDatabase.JobsChannel}', @queue) FROM inserted
        """;

    // Leasable: ready and due, or leased with the lease run out and leases left. The turn of a job is the number of
    // jobs its fair-share key holds leased now plus its place among its key's leasable jobs, so a key that holds
    // little capacity goes before one that holds much, and a batch takes from every key in turn. Between keys with
    // the same turn, the key served longest ago goes first (job_fair_keys), so keys take turns even when workers
    // finish their jobs at once and hold nothing. Then priority, then age. The locking step repeats the condition
    // of a leasable job: a row another worker leased after this statement's snapshot is checked again when it is
    // locked, and only the locking step's own conditions are checked then.
    // (Without it, two workers could lease one job.)
    private const string Lease = """
        WITH inflight AS (
            SELECT fair_key, count(*) AS held
            FROM jobs
            WHERE queue = @queue AND status = 'leased' AND lease_until > @now
            GROUP BY fair_key),
        ranked AS (
            SELECT j.id, j.priority, coalesce(f.last_turn, 0) AS last_turn,
                   coalesce(i.held, 0) + row_number() OVER (PARTITION BY j.fair_key ORDER BY j.priority DESC, j.id) AS turn
            FROM jobs j
            LEFT JOIN inflight i ON i.fair_key IS NOT DISTINCT FROM j.fair_key
            LEFT JOIN job_fair_keys f ON f.queue = j.queue AND f.fair_key = coalesce(j.fair_key, '')
            WHERE j.queue = @queue
              AND (@fair_key::varchar IS NULL OR j.fair_key = @fair_key)
              AND ((j.status = 'ready' AND j.available_at <= @now)
                   OR (j.status = 'leased' AND j.lease_until <= @now AND j.attempt < j.max_attempts))
            ORDER BY turn, last_turn, j.priority DESC, j.id
            LIMIT @scan),
        picked AS (
            SELECT j.id, j.fair_key, r.turn, r.last_turn, r.priority
            FROM jobs j
            JOIN ranked r ON r.id = j.id
            WHERE (j.status = 'ready' AND j.available_at <= @now)
               OR (j.status = 'leased' AND j.lease_until <= @now AND j.attempt < j.max_attempts)
            ORDER BY r.turn, r.last_turn, r.priority DESC, j.id
            LIMIT @count
            FOR UPDATE OF j SKIP LOCKED),
        served AS (
            INSERT INTO job_fair_keys (queue, fair_key, last_turn)
            SELECT @queue, keys.fair_key, nextval('job_fair_turns')
            FROM (SELECT DISTINCT coalesce(fair_key, '') AS fair_key FROM picked) keys
            ON CONFLICT (queue, fair_key) DO UPDATE SET last_turn = EXCLUDED.last_turn)
        UPDATE jobs
        SET status = 'leased', attempt = jobs.attempt + 1, lease_token = gen_random_uuid(), lease_owner = @owner, lease_until = @until
        FROM picked
        WHERE jobs.id = picked.id
        RETURNING jobs.payload::text, jobs.lease_token, jobs.attempt, jobs.lease_until, picked.turn, picked.last_turn, picked.priority, jobs.id
        """;

    private const string Held = "lease_token = @token AND status = 'leased' AND lease_until > @now";

    private const string Renew = $"UPDATE jobs SET lease_until = @until WHERE {Held}";

    private const string Complete = $"DELETE FROM jobs WHERE {Held}";

    private const string Abandon = $"""
        WITH given AS (
            UPDATE jobs
            SET status = 'ready', lease_token = NULL, lease_owner = NULL, lease_until = NULL, available_at = @available_at,
                last_error = coalesce(@reason, last_error), attempt = attempt - @uncount
            WHERE {Held}
            RETURNING queue)
        SELECT pg_notify('{QueueDatabase.JobsChannel}', queue) FROM given
        """;

    private const string DeadLetter = $"""
        WITH dead AS (
            DELETE FROM jobs WHERE {Held}
            RETURNING id, queue, job_id, job_type, payload, workspace_id, fair_key, priority, attempt, enqueued_at)
        INSERT INTO job_dead_letters (id, queue, job_id, job_type, payload, workspace_id, fair_key, priority, attempt, reason, enqueued_at, dead_at)
        SELECT id, queue, job_id, job_type, payload, workspace_id, fair_key, priority, attempt, @reason, enqueued_at, @now FROM dead
        """;

    private const string Stats = """
        SELECT
            count(*) FILTER (WHERE (status = 'ready' AND available_at <= @now) OR (status = 'leased' AND lease_until <= @now AND attempt < max_attempts)),
            count(*) FILTER (WHERE status = 'leased' AND (lease_until > @now OR attempt >= max_attempts)),
            count(*) FILTER (WHERE status = 'ready' AND available_at > @now),
            (SELECT count(*) FROM job_dead_letters WHERE queue = @queue),
            min(CASE WHEN status = 'ready' AND available_at <= @now THEN available_at
                     WHEN status = 'leased' AND lease_until <= @now AND attempt < max_attempts THEN lease_until END)
        FROM jobs
        WHERE queue = @queue
        """;

    private const string DeadLetters = """
        SELECT id, payload::text, attempt, reason, enqueued_at, dead_at, queue, job_id, job_type, workspace_id
        FROM job_dead_letters
        WHERE (@queue::varchar IS NULL OR queue = @queue) AND (@after::bigint IS NULL OR id < @after)
        ORDER BY id DESC
        LIMIT @limit
        """;

    // The dead letter goes back as a new row with its attempts reset, and leaves the dead letters, in one statement: a
    // second re-drive of the same id finds nothing.
    private const string Redrive = $"""
        WITH revived AS (
            DELETE FROM job_dead_letters WHERE id = @id
            RETURNING queue, job_id, job_type, payload, workspace_id, fair_key, priority),
        inserted AS (
            INSERT INTO jobs (queue, job_id, job_type, payload, workspace_id, fair_key, priority, status, available_at, max_attempts, enqueued_at)
            SELECT queue, job_id, job_type, payload, workspace_id, fair_key, priority, 'ready', @now, @max_attempts, @now FROM revived
            RETURNING queue, payload, job_id, job_type, workspace_id)
        SELECT payload::text, pg_notify('{QueueDatabase.JobsChannel}', queue)::text, queue, job_id, job_type, workspace_id FROM inserted
        """;

    private const string Discard = "DELETE FROM job_dead_letters WHERE id = @id";

    /// <inheritdoc />
    public QueueCapabilities Capabilities =>
        QueueCapabilities.Priorities | QueueCapabilities.DelayedDelivery | QueueCapabilities.PushSignals | QueueCapabilities.Deduplication
        | QueueCapabilities.FairShare | QueueCapabilities.UncountedRelease;

    /// <inheritdoc />
    public async Task EnqueueAsync(JobEnvelope job, EnqueueOptions? options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        var now = timeProvider.GetUtcNow();
        await database.ExecuteAsync(
            Enqueue,
            cancellationToken,
            ("queue", job.Queue),
            ("job_id", job.JobId),
            ("job_type", job.JobType),
            ("payload", JsonSerializer.Serialize(job, _json)),
            ("workspace_id", job.Workspace?.Value),
            ("fair_key", job.FairShareKey),
            ("priority", options?.Priority ?? 0),
            ("dedup_key", options?.DeduplicationKey),
            ("available_at", now + (options?.Delay ?? TimeSpan.Zero)),
            ("max_attempts", database.Options.MaximumLeases),
            ("now", now)).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<LeasedJob>> LeaseAsync(LeaseRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.MaximumCount);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(request.VisibilityTimeout, TimeSpan.Zero);

        var now = timeProvider.GetUtcNow();
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = QueueDatabase.Command(
                connection,
                Lease,
                ("queue", request.Queue),
                ("fair_key", request.FairShareKey),
                ("now", now),
                ("until", now + request.VisibilityTimeout),
                ("owner", request.WorkerId),
                ("count", request.MaximumCount),
                ("scan", (request.MaximumCount * 4) + 64));
            await using (command.ConfigureAwait(false))
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    var leased = new List<(LeasedJob Job, long Turn, long LastTurn, int Priority, long Id)>();
                    var unreadable = new List<(LeaseToken Token, string Problem)>();
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        var token = new LeaseToken(reader.GetGuid(1).ToString("N"));
                        if (Envelope(reader.GetString(0), out var problem) is not { } envelope)
                        {
                            unreadable.Add((token, problem!));
                            continue;
                        }

                        var job = new LeasedJob(
                            envelope,
                            token,
                            reader.GetInt32(2),
                            await reader.GetFieldValueAsync<DateTimeOffset>(3, cancellationToken).ConfigureAwait(false));
                        leased.Add((job, reader.GetInt64(4), reader.GetInt64(5), reader.GetInt32(6), reader.GetInt64(7)));
                    }

                    await reader.DisposeAsync().ConfigureAwait(false);

                    // A job whose payload is not an envelope can never run: it is set aside at once, so that it neither
                    // fails every lease of its queue nor waits for its attempts to run out.
                    foreach (var (token, problem) in unreadable)
                    {
                        await database.ExecuteAsync(DeadLetter, cancellationToken, ("token", Guid(token)), ("now", now), ("reason", $"{UnreadableReason} {problem}")).ConfigureAwait(false);
                    }

                    // An update returns its rows in no particular order; the caller gets them in the order they were chosen.
                    return [.. leased.OrderBy(row => row.Turn).ThenBy(row => row.LastTurn).ThenByDescending(row => row.Priority).ThenBy(row => row.Id).Select(row => row.Job)];
                }
            }
        }
    }

    /// <inheritdoc />
    public async Task RenewAsync(LeaseToken token, TimeSpan extension, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(extension, TimeSpan.Zero);
        var now = timeProvider.GetUtcNow();
        Changed(await database.ExecuteAsync(Renew, cancellationToken, ("token", Guid(token)), ("now", now), ("until", now + extension)).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async Task CompleteAsync(LeaseToken token, CancellationToken cancellationToken) =>
        Changed(await database.ExecuteAsync(Complete, cancellationToken, ("token", Guid(token)), ("now", timeProvider.GetUtcNow())).ConfigureAwait(false));

    /// <inheritdoc />
    public Task AbandonAsync(LeaseToken token, TimeSpan? delay, string? reason, CancellationToken cancellationToken) =>
        GiveBackAsync(token, delay, reason, uncount: false, cancellationToken);

    /// <inheritdoc />
    public Task ReleaseAsync(LeaseToken token, CancellationToken cancellationToken) =>
        GiveBackAsync(token, delay: null, reason: null, uncount: true, cancellationToken);

    /// <inheritdoc />
    public async Task DeadLetterAsync(LeaseToken token, string reason, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        Changed(await database.ExecuteAsync(DeadLetter, cancellationToken, ("token", Guid(token)), ("now", timeProvider.GetUtcNow()), ("reason", reason)).ConfigureAwait(false));
    }

    /// <inheritdoc />
    public async Task<QueueStats> GetStatsAsync(string queue, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queue);
        var now = timeProvider.GetUtcNow();
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = QueueDatabase.Command(connection, Stats, ("queue", queue), ("now", now));
            await using (command.ConfigureAwait(false))
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    await reader.ReadAsync(cancellationToken).ConfigureAwait(false);
                    var oldest = await reader.IsDBNullAsync(4, cancellationToken).ConfigureAwait(false)
                        ? (TimeSpan?)null
                        : now - await reader.GetFieldValueAsync<DateTimeOffset>(4, cancellationToken).ConfigureAwait(false);
                    return new QueueStats(queue, reader.GetInt64(0), reader.GetInt64(1), reader.GetInt64(2), reader.GetInt64(3), oldest);
                }
            }
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<QueueSignal> WaitForWorkAsync(string queue, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(queue);

        // Work that arrived before the worker started listening must not be missed.
        yield return new QueueSignal(queue);

        var listener = await Listening.StartAsync(database, QueueDatabase.JobsChannel, cancellationToken).ConfigureAwait(false);
        await using (listener.ConfigureAwait(false))
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                // A notification for this queue ends the wait at once; without one the worker looks anyway after the interval.
                await listener.WaitAsync(queue, database.Options.PollInterval, cancellationToken).ConfigureAwait(false);
                yield return new QueueSignal(queue);
            }
        }
    }

    private async Task GiveBackAsync(LeaseToken token, TimeSpan? delay, string? reason, bool uncount, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = QueueDatabase.Command(
                connection,
                Abandon,
                ("token", Guid(token)),
                ("now", now),
                ("available_at", now + (delay ?? TimeSpan.Zero)),
                ("reason", reason),
                ("uncount", uncount ? 1 : 0));
            await using (command.ConfigureAwait(false))
            {
                // The statement returns one row per job given back: the notification.
                var given = 0;
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        given++;
                    }
                }

                Changed(given);
            }
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<DeadLetter>> ListDeadLettersAsync(string? queue, string? after, int limit, CancellationToken cancellationToken)
    {
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = QueueDatabase.Command(connection, DeadLetters, ("queue", queue), ("after", IdOf(after)), ("limit", Math.Clamp(limit, 1, 200)));
            await using (command.ConfigureAwait(false))
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    var letters = new List<DeadLetter>();
                    while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                    {
                        // A letter whose payload is not an envelope is listed from its columns, never failing the list.
                        var envelope = Envelope(reader.GetString(1), out _);
                        letters.Add(new DeadLetter(
                            reader.GetInt64(0).ToString(System.Globalization.CultureInfo.InvariantCulture),
                            envelope ?? FromColumns(reader, 6),
                            reader.GetInt32(2),
                            reader.GetString(3),
                            await reader.GetFieldValueAsync<DateTimeOffset>(4, cancellationToken).ConfigureAwait(false),
                            await reader.GetFieldValueAsync<DateTimeOffset>(5, cancellationToken).ConfigureAwait(false))
                        { PayloadUnreadable = envelope is null });
                    }

                    return letters;
                }
            }
        }
    }

    /// <inheritdoc />
    public async Task<JobEnvelope?> RedriveAsync(string id, CancellationToken cancellationToken)
    {
        if (IdOf(id) is not { } key)
        {
            return null;
        }

        var now = timeProvider.GetUtcNow();
        var connection = await database.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using (connection.ConfigureAwait(false))
        {
            var command = QueueDatabase.Command(connection, Redrive, ("id", key), ("now", now), ("max_attempts", database.Options.MaximumLeases));
            await using (command.ConfigureAwait(false))
            {
                var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
                await using (reader.ConfigureAwait(false))
                {
                    return await reader.ReadAsync(cancellationToken).ConfigureAwait(false)
                        ? Envelope(reader.GetString(0), out _) ?? FromColumns(reader, 2)
                        : null;
                }
            }
        }
    }

    /// <inheritdoc />
    public async Task<bool> DiscardAsync(string id, CancellationToken cancellationToken) =>
        IdOf(id) is { } key && await database.ExecuteAsync(Discard, cancellationToken, ("id", key)).ConfigureAwait(false) > 0;

    /// <summary>The start of the reason a job whose payload is not a job envelope is set aside with.</summary>
    internal const string UnreadableReason = "The job's payload is not a job envelope, so no worker can run it:";

    // The envelope a payload holds, or null with the problem when it holds none.
    private static JobEnvelope? Envelope(string payload, out string? problem)
    {
        try
        {
            problem = null;
            return JsonSerializer.Deserialize<JobEnvelope>(payload, _json) ?? throw new JsonException("The payload is null.");
        }
        catch (JsonException exception)
        {
            problem = exception.Message;
            return null;
        }
    }

    // What the queue keeps of a job beside its payload, from four columns: queue, job id, job type, workspace.
    private static JobEnvelope FromColumns(NpgsqlDataReader reader, int first) => new()
    {
        Queue = reader.GetString(first),
        JobId = reader.GetString(first + 1),
        JobType = reader.GetString(first + 2),
        Workspace = reader.IsDBNull(first + 3) ? null : new WorkspaceId(reader.GetGuid(first + 3)),
    };

    // A dead letter's id is the number of its job's row; anything else names none.
    private static long? IdOf(string? id) =>
        long.TryParse(id, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;

    private static Guid Guid(LeaseToken token) =>
        System.Guid.TryParseExact(token.Value, "N", out var value)
            ? value
            : throw new PermanentPortException("The lease token was not issued by this queue.");

    private static void Changed(int rows)
    {
        if (rows == 0)
        {
            throw new PermanentPortException("The lease is no longer held: it expired, or the job was completed or given back.");
        }
    }
}

/// <summary>A connection that listens on a channel and tells when a notification with a given payload arrives.</summary>
internal sealed class Listening : IAsyncDisposable
{
    private readonly NpgsqlConnection _connection;
    private readonly HashSet<string> _pending = new(StringComparer.Ordinal);
    private readonly Lock _gate = new();

    private Listening(NpgsqlConnection connection)
    {
        _connection = connection;
        _connection.Notification += (_, notification) =>
        {
            lock (_gate)
            {
                _pending.Add(notification.Payload);
            }
        };
    }

    public static async Task<Listening> StartAsync(QueueDatabase database, string channel, CancellationToken cancellationToken)
    {
        var connection = database.CreateListener();
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            var listen = new NpgsqlCommand($"LISTEN {channel}", connection);
            await using (listen.ConfigureAwait(false))
            {
                await listen.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }

            return new Listening(connection);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Waits until a notification with the payload arrives or the time runs out. True for a notification.</summary>
    public async Task<bool> WaitAsync(string payload, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = Environment.TickCount64 + (long)timeout.TotalMilliseconds;
        while (true)
        {
            if (Take(payload))
            {
                return true;
            }

            var left = deadline - Environment.TickCount64;
            if (left <= 0)
            {
                return false;
            }

            await _connection.WaitAsync(TimeSpan.FromMilliseconds(left), cancellationToken).ConfigureAwait(false);
        }
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();

    private bool Take(string payload)
    {
        lock (_gate)
        {
            return _pending.Remove(payload);
        }
    }
}
