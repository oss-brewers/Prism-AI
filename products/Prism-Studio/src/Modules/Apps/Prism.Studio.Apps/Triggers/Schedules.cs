using System.Text.Json;
using Cronos;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Apps.Management;
using Prism.Studio.Apps.Running;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Messaging;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Telemetry;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Triggers;

/// <summary>A schedule's expression and time zone (L07, section 7.1): five cron fields read by the Cronos library in an IANA time zone, whose rules
/// decide a daylight-saving gap (the time runs when the clocks go forward) and an overlap (it runs once).</summary>
public static class ScheduleCron
{
    /// <summary>The expression and the zone, or the fields that cannot be read.</summary>
    public static Result<(CronExpression Expression, TimeZoneInfo Zone)> Parse(string? cron, string? timeZone)
    {
        var fields = new List<FieldError>();
        CronExpression? expression = null;
        try
        {
            expression = CronExpression.Parse(cron?.Trim() ?? string.Empty, CronFormat.Standard);
        }
        catch (CronFormatException failure)
        {
            fields.Add(new FieldError("cron", "invalid", $"Give five cron fields, such as 0 9 * * 1-5: {failure.Message}"));
        }

        TimeZoneInfo? zone = null;
        try
        {
            zone = string.IsNullOrWhiteSpace(timeZone) ? TimeZoneInfo.Utc : TimeZoneInfo.FindSystemTimeZoneById(timeZone.Trim());
        }
        catch (Exception failure) when (failure is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            fields.Add(new FieldError("timeZone", "invalid", $"There is no time zone '{timeZone}'; name one such as Europe/London."));
        }

        return fields.Count > 0 || expression is null || zone is null
            ? new Error("studio.validation", "The schedule's expression or time zone cannot be read.", ErrorKind.Validation) { Fields = fields }
            : (expression, zone);
    }

    /// <summary>The first time after <paramref name="after"/> that an expression names in a zone, in UTC; null when it never comes again or cannot be read.</summary>
    public static DateTimeOffset? NextAfter(string cron, string timeZone, DateTimeOffset after) =>
        Parse(cron, timeZone) is { IsSuccess: true } parsed ? parsed.Value!.Expression.GetNextOccurrence(after, parsed.Value.Zone)?.ToUniversalTime() : null;
}

/// <summary>A schedule as its routes give it.</summary>
public sealed record ScheduleView
{
    /// <summary>The schedule.</summary>
    public required Guid Id { get; init; }

    /// <summary>Its five cron fields.</summary>
    public required string Cron { get; init; }

    /// <summary>The IANA time zone they are read in.</summary>
    public required string TimeZone { get; init; }

    /// <summary>The run's input: <c>{ text, fields }</c>.</summary>
    public required JsonElement Input { get; init; }

    /// <summary>What a time missed by more than a minute becomes: <c>run_once</c> or <c>skip</c>.</summary>
    public required string OnMissed { get; init; }

    /// <summary>Whether it fires.</summary>
    public required bool Enabled { get; init; }

    /// <summary>When it fires next; absent while it is disabled.</summary>
    public DateTimeOffset? NextDueAt { get; init; }

    /// <summary>When it last fired.</summary>
    public DateTimeOffset? LastFiredAt { get; init; }

    /// <summary>The run it last started.</summary>
    public string? LastRunId { get; init; }

    /// <summary>Its failures in a row; at five it is disabled.</summary>
    public required int ConsecutiveFailures { get; init; }

    /// <summary>When it last skipped a missed time.</summary>
    public DateTimeOffset? LastSkippedAt { get; init; }

    /// <summary>Why it last failed or skipped.</summary>
    public string? LastError { get; init; }

    /// <summary>When it was made.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When it last changed.</summary>
    public required DateTimeOffset UpdatedAt { get; init; }
}

/// <summary>A schedule's run input.</summary>
public sealed record ScheduleInput
{
    /// <summary>The message.</summary>
    public string? Text { get; init; }

    /// <summary>The form's fields, for a flow.</summary>
    public JsonElement? Fields { get; init; }
}

/// <summary>The body of <c>POST …/schedules</c> and <c>PATCH …/schedules/{schedule}</c>; on a change, what is absent stays.</summary>
public sealed record ScheduleBody
{
    /// <summary>Five cron fields.</summary>
    public string? Cron { get; init; }

    /// <summary>An IANA time zone; UTC when absent on a new schedule.</summary>
    public string? TimeZone { get; init; }

    /// <summary>The run's input.</summary>
    public ScheduleInput? Input { get; init; }

    /// <summary><c>run_once</c> (the default) or <c>skip</c>.</summary>
    public string? OnMissed { get; init; }

    /// <summary>Whether it fires; enabling it again clears its failures.</summary>
    public bool? Enabled { get; init; }
}

/// <summary>The schedules of an app of kind <c>schedule</c> (T9.4; design 06, section 7.3): listed by whoever sees the app, made, changed and deleted by
/// whoever may edit it, each change audited. Its next due time is computed when it is saved.</summary>
public sealed class ScheduleService(StudioDataSource source, IWorkspaceContext context, IPermissionService permissions, TimeProvider time)
{
    /// <summary>The most schedules one app has.</summary>
    public const int MaxPerApp = 20;

    /// <summary>The audit actions.</summary>
    public const string CreatedAction = "studio.schedule.created", ChangedAction = "studio.schedule.changed", DeletedAction = "studio.schedule.deleted";

    private const string Columns = """
        id, cron, time_zone, input::text, on_missed, enabled, next_due_at, last_fired_at, last_run_id, consecutive_failures, last_skipped_at, last_error,
        created_at, updated_at
        """;

    /// <summary>An app's schedules, oldest first.</summary>
    public async Task<Result<Kernel.Paging.Page<ScheduleView>>> ListAsync(string app, CancellationToken ct)
    {
        var found = await AppRecords.RequireAsync(source, context, permissions, app, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        await using var tx = await source.BeginForAsync(context.RequireWorkspace(), ct);
        await using var read = tx.Command($"SELECT {Columns} FROM prism_studio.schedules WHERE app_id = @app ORDER BY created_at, id");
        read.Parameters.AddWithValue("app", found.Value!.App.Id);
        var views = new List<ScheduleView>();
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            views.Add(View(reader));
        }

        return new Kernel.Paging.Page<ScheduleView>(views, null);
    }

    /// <summary>Makes a schedule for an app of kind schedule.</summary>
    public async Task<Result<ScheduleView>> CreateAsync(string app, ScheduleBody? body, CancellationToken ct)
    {
        var found = await RequireScheduleAppAsync(app, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        if (body is null)
        {
            return AppRecords.Field("cron", "Send the schedule's cron fields and time zone.");
        }

        var settings = Check(body, null);
        if (!settings.IsSuccess)
        {
            return settings.Error!;
        }

        var principal = context.RequirePrincipal();
        var now = AppRecords.Micro(time.GetUtcNow());
        var (cron, zone, input, onMissed, enabled) = settings.Value;
        var id = Guid.CreateVersion7(now);
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        await using (var count = tx.Command("SELECT count(*) FROM prism_studio.schedules WHERE app_id = @app"))
        {
            count.Parameters.AddWithValue("app", found.Value!.App.Id);
            if ((long)(await count.ExecuteScalarAsync(ct))! >= MaxPerApp)
            {
                return AppRecords.Field("cron", $"An app has at most {MaxPerApp} schedules.", "limit");
            }
        }

        await using (var insert = tx.Command("""
            INSERT INTO prism_studio.schedules (id, workspace_id, app_id, cron, time_zone, input, on_missed, enabled, next_due_at, created_by, created_at, updated_at)
            VALUES (@id, @w, @app, @cron, @zone, @input, @missed, @enabled, @next, @by, @now, @now)
            """))
        {
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("w", principal.Workspace.Value);
            insert.Parameters.AddWithValue("app", found.Value.App.Id);
            insert.Parameters.AddWithValue("cron", cron);
            insert.Parameters.AddWithValue("zone", zone);
            insert.Parameters.AddWithValue("input", NpgsqlDbType.Jsonb, input.GetRawText());
            insert.Parameters.AddWithValue("missed", onMissed);
            insert.Parameters.AddWithValue("enabled", enabled);
            insert.Parameters.Add(new NpgsqlParameter("next", NpgsqlDbType.TimestampTz) { Value = enabled ? (object?)ScheduleCron.NextAfter(cron, zone, now) ?? DBNull.Value : DBNull.Value });
            insert.Parameters.AddWithValue("by", AppRecords.PersonOf(principal));
            insert.Parameters.AddWithValue("now", now);
            await insert.ExecuteNonQueryAsync(ct);
        }

        await TriggerSupport.AuditAsync(tx, principal, CreatedAction, ResourceKinds.App, found.Value.App.Id.ToString("D"),
            new Dictionary<string, string> { ["schedule"] = id.ToString("D"), ["cron"] = cron, ["timeZone"] = zone }, now, ct);
        var view = await ReadAsync(tx, id, ct);
        await tx.CommitAsync(ct);
        return view!;
    }

    /// <summary>Changes a schedule; what the body leaves out stays. Enabling it again clears its failures.</summary>
    public async Task<Result<ScheduleView>> UpdateAsync(string app, Guid schedule, ScheduleBody? body, CancellationToken ct)
    {
        var found = await RequireScheduleAppAsync(app, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var principal = context.RequirePrincipal();
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        var current = await ReadAsync(tx, schedule, ct, found.Value!.App.Id, forUpdate: true);
        if (current is null)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "The app has no such schedule.");
        }

        var settings = Check(body ?? new ScheduleBody(), current);
        if (!settings.IsSuccess)
        {
            return settings.Error!;
        }

        var now = AppRecords.Micro(time.GetUtcNow());
        var (cron, zone, input, onMissed, enabled) = settings.Value;
        await using (var update = tx.Command("""
            UPDATE prism_studio.schedules
               SET cron = @cron, time_zone = @zone, input = @input, on_missed = @missed, enabled = @enabled, next_due_at = @next, updated_at = @now,
                   consecutive_failures = CASE WHEN @enabled AND NOT enabled THEN 0 ELSE consecutive_failures END
             WHERE id = @id
            """))
        {
            update.Parameters.AddWithValue("id", schedule);
            update.Parameters.AddWithValue("cron", cron);
            update.Parameters.AddWithValue("zone", zone);
            update.Parameters.AddWithValue("input", NpgsqlDbType.Jsonb, input.GetRawText());
            update.Parameters.AddWithValue("missed", onMissed);
            update.Parameters.AddWithValue("enabled", enabled);
            update.Parameters.Add(new NpgsqlParameter("next", NpgsqlDbType.TimestampTz) { Value = enabled ? (object?)ScheduleCron.NextAfter(cron, zone, now) ?? DBNull.Value : DBNull.Value });
            update.Parameters.AddWithValue("now", now);
            await update.ExecuteNonQueryAsync(ct);
        }

        await TriggerSupport.AuditAsync(tx, principal, ChangedAction, ResourceKinds.App, found.Value.App.Id.ToString("D"),
            new Dictionary<string, string> { ["schedule"] = schedule.ToString("D"), ["cron"] = cron, ["timeZone"] = zone, ["enabled"] = enabled ? "true" : "false" }, now, ct);
        var view = await ReadAsync(tx, schedule, ct);
        await tx.CommitAsync(ct);
        return view!;
    }

    /// <summary>Deletes a schedule.</summary>
    public async Task<Result<bool>> DeleteAsync(string app, Guid schedule, CancellationToken ct)
    {
        var found = await AppRecords.RequireAsync(source, context, permissions, app, Permission.Edit, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var principal = context.RequirePrincipal();
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        await using (var delete = tx.Command("DELETE FROM prism_studio.schedules WHERE id = @id AND app_id = @app"))
        {
            delete.Parameters.AddWithValue("id", schedule);
            delete.Parameters.AddWithValue("app", found.Value!.App.Id);
            if (await delete.ExecuteNonQueryAsync(ct) == 0)
            {
                return StudioErrors.Create(StudioErrors.NotFound, "The app has no such schedule.");
            }
        }

        await TriggerSupport.AuditAsync(tx, principal, DeletedAction, ResourceKinds.App, found.Value.App.Id.ToString("D"),
            new Dictionary<string, string> { ["schedule"] = schedule.ToString("D") }, AppRecords.Micro(time.GetUtcNow()), ct);
        await tx.CommitAsync(ct);
        return true;
    }

    private async Task<Result<AppRecord>> RequireScheduleAppAsync(string app, CancellationToken ct)
    {
        var found = await AppRecords.RequireAsync(source, context, permissions, app, Permission.Edit, ct);
        if (found.IsSuccess && found.Value!.App.Kind != AppKind.Schedule)
        {
            return AppRecords.Field("app", "Only an app of kind schedule has schedules.", "kind");
        }

        return found;
    }

    // The body's settings over the current ones, checked: the expression and the zone, the policy and the input.
    private static Result<(string Cron, string Zone, JsonElement Input, string OnMissed, bool Enabled)> Check(ScheduleBody body, ScheduleView? current)
    {
        var cron = body.Cron?.Trim() ?? current?.Cron;
        var zone = body.TimeZone is { } named ? (named.Trim().Length == 0 ? "UTC" : named.Trim()) : current?.TimeZone ?? "UTC";
        var parsed = ScheduleCron.Parse(cron, zone);
        var fields = parsed.IsSuccess ? [] : parsed.Error!.Fields.ToList();
        var onMissed = body.OnMissed?.Trim() ?? current?.OnMissed ?? "run_once";
        if (onMissed is not ("run_once" or "skip"))
        {
            fields.Add(new FieldError("onMissed", "invalid", "A missed time is run once (run_once) or skipped (skip)."));
        }

        var input = current?.Input ?? JsonSerializer.SerializeToElement(new { text = string.Empty, fields = new { } });
        if (body.Input is { } given)
        {
            if (given.Text is { Length: > 32_000 })
            {
                fields.Add(new FieldError("input.text", "invalid", "The message has at most 32,000 characters."));
            }

            if (given.Fields is { ValueKind: not (JsonValueKind.Object or JsonValueKind.Null or JsonValueKind.Undefined) })
            {
                fields.Add(new FieldError("input.fields", "invalid", "The fields are an object."));
            }

            input = JsonSerializer.SerializeToElement(new
            {
                text = given.Text ?? string.Empty,
                fields = given.Fields is { ValueKind: JsonValueKind.Object } f ? f : JsonSerializer.SerializeToElement(new { }),
            });
        }

        if (fields.Count > 0)
        {
            return new Error("studio.validation", "The schedule is not valid.", ErrorKind.Validation) { Fields = fields };
        }

        return (cron!, zone, input, onMissed, body.Enabled ?? current?.Enabled ?? true);
    }

    private static async Task<ScheduleView?> ReadAsync(StudioTransaction tx, Guid id, CancellationToken ct, Guid? app = null, bool forUpdate = false)
    {
        await using var read = tx.Command($"SELECT {Columns} FROM prism_studio.schedules WHERE id = @id{(app is null ? string.Empty : " AND app_id = @app")}{(forUpdate ? " FOR UPDATE" : string.Empty)}");
        read.Parameters.AddWithValue("id", id);
        if (app is { } owner)
        {
            read.Parameters.AddWithValue("app", owner);
        }

        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? View(reader) : null;
    }

    private static ScheduleView View(NpgsqlDataReader r) => new()
    {
        Id = r.GetGuid(0),
        Cron = r.GetString(1),
        TimeZone = r.GetString(2),
        Input = JsonElement.Parse(r.GetString(3)),
        OnMissed = r.GetString(4),
        Enabled = r.GetBoolean(5),
        NextDueAt = r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6),
        LastFiredAt = r.IsDBNull(7) ? null : r.GetFieldValue<DateTimeOffset>(7),
        LastRunId = r.IsDBNull(8) ? null : r.GetString(8),
        ConsecutiveFailures = r.GetInt32(9),
        LastSkippedAt = r.IsDBNull(10) ? null : r.GetFieldValue<DateTimeOffset>(10),
        LastError = r.IsDBNull(11) ? null : r.GetString(11),
        CreatedAt = r.GetFieldValue<DateTimeOffset>(12),
        UpdatedAt = r.GetFieldValue<DateTimeOffset>(13),
    };
}

/// <summary>What one dispatch did: the schedules it fired and those whose missed time it skipped.</summary>
/// <param name="Fired">The schedules a job was enqueued for, with their due times.</param>
/// <param name="Skipped">The schedules that skipped a missed time.</param>
public sealed record DispatchOutcome(IReadOnlyList<(Guid Schedule, DateTimeOffset Due)> Fired, IReadOnlyList<Guid> Skipped);

/// <summary>The dispatch of schedules (L07, section 7.1), every 15 seconds under the lease <c>schedule-dispatch</c>: the due schedules are locked with
/// <c>SKIP LOCKED</c>, so that two dispatchers never take one; each due time becomes a job in the same transaction that moves the schedule to its next
/// time, the first after the due time and now in its zone. A time missed by more than a minute is skipped when the schedule says so; otherwise it is
/// run once, however many were missed. The job's run has the key <c>schedule:&lt;id&gt;:&lt;due&gt;</c>, so a due time starts one run whichever
/// instance dispatched it and however often.</summary>
public sealed partial class ScheduleDispatcher(StudioDataSource source, SystemScope system, TimeProvider time, ILogger<ScheduleDispatcher> logger)
{
    /// <summary>The lease.</summary>
    public const string LeaseName = "schedule-dispatch";

    /// <summary>The queue of the jobs that start the runs.</summary>
    public const string Queue = "apps.schedule";

    /// <summary>The kind of those jobs.</summary>
    public const string Kind = "schedule.fire";

    /// <summary>How late a time may be dispatched and still not be missed.</summary>
    public static readonly TimeSpan Late = TimeSpan.FromSeconds(60);

    /// <summary>Fires the due schedules once.</summary>
    public async Task<DispatchOutcome> RunOnceAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var fired = new List<(Guid, DateTimeOffset)>();
        var skipped = new List<Guid>();
        using (system.Begin(LeaseName))
        {
            await using var tx = await source.BeginAsync(ct);
            var due = new List<(Guid Id, string Workspace, Guid App, string Cron, string Zone, DateTimeOffset Due, string OnMissed)>();
            await using (var read = tx.Command("""
                SELECT id, workspace_id, app_id, cron, time_zone, next_due_at, on_missed
                  FROM prism_studio.schedules
                 WHERE enabled AND next_due_at <= @now
                 ORDER BY next_due_at
                 LIMIT 100
                   FOR UPDATE SKIP LOCKED
                """))
            {
                read.Parameters.AddWithValue("now", now);
                await using var reader = await read.ExecuteReaderAsync(ct);
                while (await reader.ReadAsync(ct))
                {
                    due.Add((reader.GetGuid(0), reader.GetString(1), reader.GetGuid(2), reader.GetString(3), reader.GetString(4), reader.GetFieldValue<DateTimeOffset>(5),
                        reader.GetString(6)));
                }
            }

            // prism.studio.scheduler.lag (design 09, section 4): the age of the oldest due schedule, nought when none is due.
            StudioInstruments.SchedulerLag.Record(due.Count == 0 ? 0 : Math.Max(0, (now - due[0].Due).TotalSeconds));

            foreach (var s in due)
            {
                var next = ScheduleCron.NextAfter(s.Cron, s.Zone, s.Due > now ? s.Due : now);
                if (now - s.Due > Late && s.OnMissed == "skip")
                {
                    await using var skip = tx.Command("""
                        UPDATE prism_studio.schedules SET next_due_at = @next, last_skipped_at = @now, last_error = @why WHERE id = @id
                        """);
                    skip.Parameters.AddWithValue("id", s.Id);
                    skip.Parameters.Add(new NpgsqlParameter("next", NpgsqlDbType.TimestampTz) { Value = (object?)next ?? DBNull.Value });
                    skip.Parameters.AddWithValue("now", now);
                    skip.Parameters.AddWithValue("why", $"The time {s.Due:u} was missed and skipped.");
                    await skip.ExecuteNonQueryAsync(ct);
                    skipped.Add(s.Id);
                    LogSkipped(logger, s.Id, s.Due);
                    continue;
                }

                await using (var job = tx.Command("""
                    INSERT INTO prism_studio.jobs (id, workspace_id, queue, kind, payload, fair_key, available_at, created_at)
                    VALUES (@id, @w, @queue, @kind, @payload, @w, @now, @now)
                    """))
                {
                    job.Parameters.AddWithValue("id", Guid.CreateVersion7(now));
                    job.Parameters.AddWithValue("w", s.Workspace);
                    job.Parameters.AddWithValue("queue", Queue);
                    job.Parameters.AddWithValue("kind", Kind);
                    job.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, JsonSerializer.Serialize(new { schedule = s.Id, app = s.App, due = s.Due }));
                    job.Parameters.AddWithValue("now", now);
                    await job.ExecuteNonQueryAsync(ct);
                }

                await using (var advance = tx.Command("UPDATE prism_studio.schedules SET next_due_at = @next, last_fired_at = @now WHERE id = @id"))
                {
                    advance.Parameters.AddWithValue("id", s.Id);
                    advance.Parameters.Add(new NpgsqlParameter("next", NpgsqlDbType.TimestampTz) { Value = (object?)next ?? DBNull.Value });
                    advance.Parameters.AddWithValue("now", now);
                    await advance.ExecuteNonQueryAsync(ct);
                }

                fired.Add((s.Id, s.Due));
            }

            await tx.CommitAsync(ct);
        }

        return new DispatchOutcome(fired, skipped);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "The schedule {Schedule} missed its time {Due} and skipped it.")]
    private static partial void LogSkipped(ILogger logger, Guid schedule, DateTimeOffset due);
}

/// <summary>The jobs that start a schedule's runs (L07, section 7.1): each starts the app's live version detached, as the app's own principal, with the
/// key <c>schedule:&lt;id&gt;:&lt;due&gt;</c>. A failure to start counts against the schedule, as does a run that fails (the run's end, through
/// <see cref="TriggerOutcomes"/>); at five in a row the schedule is disabled and its owner told, by the audit record and the event
/// <c>studio.schedule.disabled</c>.</summary>
public sealed partial class ScheduleRuns(IJobQueue jobs, StudioDataSource source, IAppRunner runner, OutboxWriter outbox, TimeProvider time, ILogger<ScheduleRuns> logger)
{
    /// <summary>Failures in a row after which a schedule is disabled.</summary>
    public const int FailureLimit = 5;

    /// <summary>The event and audit action of a schedule disabled by its failures.</summary>
    public const string DisabledEvent = "studio.schedule.disabled";

    private readonly string _worker = $"{Environment.MachineName}/{Guid.NewGuid():N}";

    /// <summary>Starts the runs of the jobs waiting now; the number it handled.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var leased = await jobs.LeaseAsync(ScheduleDispatcher.Queue, _worker, 20, TimeSpan.FromMinutes(1), ct);
        foreach (var job in leased)
        {
            try
            {
                await FireAsync(job, ct);
                await jobs.CompleteAsync(job.Id, _worker, ct);
            }
            catch (Exception failure) when (failure is not OperationCanceledException)
            {
                LogFailed(logger, job.Id, failure.GetType().Name);
                await jobs.FailAsync(job.Id, _worker, job.Attempts < 5 ? time.GetUtcNow().AddSeconds(5 * job.Attempts) : null, ct);
            }
        }

        return leased.Count;
    }

    /// <summary>Starts the run of one job.</summary>
    public async Task FireAsync(LeasedJob job, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(job);
        var workspace = new WorkspaceId(job.Workspace!);
        var schedule = job.Payload.GetProperty("schedule").GetGuid();
        var app = job.Payload.GetProperty("app").GetGuid();
        var due = job.Payload.GetProperty("due").GetDateTimeOffset();
        JsonElement input;
        await using (var tx = await source.BeginForAsync(workspace, ct))
        {
            await using var read = tx.Command("SELECT input::text FROM prism_studio.schedules WHERE id = @id");
            read.Parameters.AddWithValue("id", schedule);
            if (await read.ExecuteScalarAsync(ct) is not string text)
            {
                return;
            }

            input = JsonElement.Parse(text);
        }

        var started = await runner.StartAsync(new AppRunRequest(AppRef.ById(app), TriggerSupport.CallerFor(workspace, app), TriggerSupport.StoredInputOf(input))
        {
            Trigger = RunTrigger.Schedule,
            Detached = true,
            IdempotencyKey = Key(schedule, due),
        }, ct);
        if (started.IsSuccess)
        {
            await using var tx = await source.BeginForAsync(workspace, ct);
            await using var update = tx.Command("UPDATE prism_studio.schedules SET last_run_id = @run, last_error = NULL WHERE id = @id");
            update.Parameters.AddWithValue("id", schedule);
            update.Parameters.AddWithValue("run", started.Value!.Run.Value);
            await update.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            return;
        }

        await FailedAsync(workspace, schedule, started.Error!.Code, ct);
    }

    /// <summary>The idempotency key of a schedule's run for one due time.</summary>
    public static string Key(Guid schedule, DateTimeOffset due) =>
        $"schedule:{schedule:N}:{due.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture)}";

    /// <summary>Counts a failure against a schedule: its last error, and at the limit the schedule disabled, audited and announced. A run's failure,
    /// named by <paramref name="endedRun"/>, is counted once however often its end is read.</summary>
    public async Task FailedAsync(WorkspaceId workspace, Guid schedule, string reason, CancellationToken ct, RunId? endedRun = null)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        Guid app, owner;
        int failures;
        await using (var update = tx.Command("""
            UPDATE prism_studio.schedules s
               SET consecutive_failures = s.consecutive_failures + 1, last_error = @why,
                   enabled = s.enabled AND s.consecutive_failures + 1 < @limit,
                   next_due_at = CASE WHEN s.consecutive_failures + 1 < @limit THEN s.next_due_at END,
                   last_ended_run_id = coalesce(@run, s.last_ended_run_id)
             WHERE s.id = @id AND (@run::text IS NULL OR s.last_ended_run_id IS DISTINCT FROM @run)
            RETURNING s.app_id, s.created_by, s.consecutive_failures
            """))
        {
            update.Parameters.AddWithValue("id", schedule);
            update.Parameters.AddWithValue("why", reason);
            update.Parameters.AddWithValue("limit", FailureLimit);
            update.Parameters.Add(new NpgsqlParameter("run", NpgsqlDbType.Text) { Value = (object?)endedRun?.Value ?? DBNull.Value });
            await using var reader = await update.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return;
            }

            (app, owner, failures) = (reader.GetGuid(0), reader.GetGuid(1), reader.GetInt32(2));
        }

        if (failures == FailureLimit)
        {
            var now = time.GetUtcNow();
            var system = new Principal(workspace, "system:scheduler", PrincipalKind.System);
            await TriggerSupport.AuditAsync(tx, system, DisabledEvent, ResourceKinds.App, app.ToString("D"),
                new Dictionary<string, string> { ["schedule"] = schedule.ToString("D"), ["failures"] = failures.ToString(System.Globalization.CultureInfo.InvariantCulture), ["reason"] = reason }, now, ct);
            await outbox.WriteAsync(tx, DisabledEvent, JsonSerializer.SerializeToElement(new { schedule, app, owner, failures, reason }), null, ct);
            LogDisabled(logger, schedule, failures);
        }

        await tx.CommitAsync(ct);
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The job {Job} of a schedule failed ({Error}); it is tried again.")]
    private static partial void LogFailed(ILogger logger, Guid job, string error);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The schedule {Schedule} failed {Failures} times in a row and is disabled.")]
    private static partial void LogDisabled(ILogger logger, Guid schedule, int failures);
}

/// <summary>Runs the triggers' periodic work in the apps role (L11, section 3): the dispatch of schedules every 15 seconds under the lease
/// <c>schedule-dispatch</c>, the queue of their runs every second, and, every hour, the webhook calls and deliveries older than 30 days deleted.</summary>
public sealed partial class TriggerWorkService(ILeaseStore leases, ScheduleDispatcher dispatcher, ScheduleRuns runs, TriggerRetention retention, TimeProvider time,
    ILogger<TriggerWorkService> logger) : BackgroundService
{
    private readonly string _holder = $"{Environment.MachineName}/{Guid.NewGuid():N}";

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var lastDispatch = DateTimeOffset.MinValue;
        var lastRetention = DateTimeOffset.MinValue;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var now = time.GetUtcNow();
                if (now - lastDispatch >= TimeSpan.FromSeconds(15))
                {
                    lastDispatch = now;
                    if (await leases.TryAcquireAsync(ScheduleDispatcher.LeaseName, _holder, TimeSpan.FromSeconds(45), stoppingToken))
                    {
                        await dispatcher.RunOnceAsync(stoppingToken);
                        if (now - lastRetention >= TimeSpan.FromHours(1))
                        {
                            lastRetention = now;
                            await retention.RunOnceAsync(stoppingToken);
                        }
                    }
                }

                await runs.RunOnceAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(1), time, stoppingToken);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A pass of the triggers' work failed ({Error}).")]
    private static partial void LogFailed(ILogger logger, string error);
}

/// <summary>Deletes the webhook calls and the outbound deliveries older than 30 days (L02, section 8), across workspaces.</summary>
public sealed class TriggerRetention(StudioDataSource source, SystemScope system, TimeProvider time)
{
    /// <summary>How long calls and deliveries are kept.</summary>
    public static readonly TimeSpan Kept = TimeSpan.FromDays(30);

    /// <summary>Deletes once; the rows deleted.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        using (system.Begin("trigger-retention"))
        {
            await using var tx = await source.BeginAsync(ct);
            var deleted = 0;
            foreach (var sql in new[]
            {
                "DELETE FROM prism_studio.webhook_calls WHERE received_at < @before",
                "DELETE FROM prism_studio.webhook_deliveries WHERE created_at < @before AND state <> 'pending'",
            })
            {
                await using var delete = tx.Command(sql);
                delete.Parameters.AddWithValue("before", time.GetUtcNow() - Kept);
                deleted += await delete.ExecuteNonQueryAsync(ct);
            }

            await tx.CommitAsync(ct);
            return deleted;
        }
    }
}
