using System.Globalization;
using System.Text.Json;
using Npgsql;
using Prism.Studio.Apps.Domain;
using Prism.Studio.Design;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Publishing;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;
using Prism.Studio.Workspaces.Policy;

namespace Prism.Studio.Apps.Management;

/// <summary>What setting a live version came to: the app, applied; or a change that waits for a second approver.</summary>
/// <param name="App">The app, when the change was applied.</param>
/// <param name="Pending">The pending change, when it waits.</param>
public sealed record LiveOutcome(AppInfoView? App, PendingLiveView? Pending);

/// <summary>An app's live version (T9.3; L09, section 3.5; L07, section 1; L02, section 6): which version of its design an app serves is one recorded
/// fact, <c>apps.live_version</c>, changed by a compare-and-set on the app with a row of <c>app_live_history</c>, the audit record
/// <c>studio.app.live_changed</c> and the event <c>studio.app.live_changed</c> in one transaction. The runner reads it once, when a run starts, so a
/// run in progress is not disturbed. A roll-back is the same change with an earlier version. Where the workspace asks for a second approver, the
/// change waits as a row in the state <c>pending</c>, listed in the inbox under <c>st:</c> and applied by an approver who did not ask for it. An
/// app may name evaluation sets, whose latest run against the version must have passed. A publication that names apps to set live
/// (<see cref="IPublicationLive"/>) makes the same change of each in its own transaction, so that the version and the switches are committed together.</summary>
public sealed class LiveVersions(StudioDataSource source, IWorkspaceContext context, IPermissionService permissions, IDesignVersions versions, IPolicyReader policies,
    OutboxWriter outbox, IEvaluationResults evaluations, TimeProvider time, IUserDirectory? directory = null, Search.ISearchLayers? layers = null) : IPendingChanges, IPublicationLive
{
    /// <summary>The kind of a pending change of a live version.</summary>
    public const string PendingKind = "live";

    /// <summary>The audit action and the event of an applied change.</summary>
    public const string ChangedEvent = "studio.app.live_changed";

    /// <summary>The audit action of a change that waits for a second approver.</summary>
    public const string RequestedAction = "studio.app.live_requested";

    /// <summary>The audit action of a change the second approver refused.</summary>
    public const string RefusedAction = "studio.app.live_refused";

    /// <summary>The code of a change made against a state that is no longer current: another change came first.</summary>
    public const string ChangedCode = "studio.app.changed";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>Makes a version of the app's design live, or stores the change for a second approver. <paramref name="ifMatch"/>, when sent, is
    /// the app's entity tag the caller read; without it the change is made against the live version read now. Either way, a change that another
    /// change overtook is refused with the current state.</summary>
    public async Task<Result<LiveOutcome>> SetAsync(string app, SetLiveBody? body, string? ifMatch, CancellationToken ct)
    {
        if (body?.Version is not { } version || version < 1)
        {
            return AppRecords.Field("version", "version is the number of a version of the app's design.");
        }

        if (body.Reason is { Length: > 2000 })
        {
            return AppRecords.Field("reason", "A reason has at most 2,000 characters.");
        }

        DateTimeOffset? expectedAt = null;
        if (!string.IsNullOrWhiteSpace(ifMatch))
        {
            expectedAt = AppRecords.TimeOf(ifMatch);
            if (expectedAt is null)
            {
                return AppRecords.Field("If-Match", "If-Match is the entity tag of the app.");
            }
        }

        var found = await AppRecords.RequireAsync(source, context, permissions, app, Permission.SetLive, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var record = found.Value!;
        if (expectedAt is { } at && at != record.App.UpdatedAt)
        {
            return Changed(record);
        }

        // The same version again changes nothing, unless the app still runs an entry of the development command.
        if (version == record.App.LiveVersion && !record.App.Settings.TryGetProperty("entry", out _))
        {
            return new LiveOutcome(record.View(), null);
        }

        var check = await CheckAsync(record, version, ct);
        if (check is not null)
        {
            return check;
        }

        var principal = context.RequirePrincipal();
        var reason = string.IsNullOrWhiteSpace(body.Reason) ? null : body.Reason.Trim();
        if ((await policies.GetEffectiveAsync(ct)).Publishing.SecondApprover)
        {
            return new LiveOutcome(null, await RequestAsync(record, version, reason, principal, ct));
        }

        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        var applied = await ApplyAsync(tx, record.App, version, record.App.LiveVersion, expectedAt, AppRecords.PersonOf(principal), principal, null, reason, null, ct);
        if (!applied.IsSuccess)
        {
            return applied.Error!;
        }

        await tx.CommitAsync(ct);
        return new LiveOutcome((await AppRecords.FindAsync(source, principal.Workspace, record.App.Id.ToString(), ct))!.View(), null);
    }

    /// <summary>The history of what was live when, newest first: each applied change, with who asked, who approved and why.</summary>
    public async Task<Result<Kernel.Paging.Page<LiveHistoryView>>> HistoryAsync(string app, string? cursor, int limit, CancellationToken ct)
    {
        var found = await AppRecords.RequireAsync(source, context, permissions, app, Permission.Read, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var offset = cursor is not null && int.TryParse(cursor, NumberStyles.None, CultureInfo.InvariantCulture, out var skip) ? skip : 0;
        var rows = new List<(Guid Id, int? From, int To, Guid By, DateTimeOffset At, Guid? Approver, string? Reason)>();
        await using (var tx = await source.BeginForAsync(context.RequireWorkspace(), ct))
        {
            await using var read = tx.Command("""
                SELECT id, from_version, to_version, requested_by, coalesce(decided_at, requested_at), decided_by, reason FROM prism_studio.app_live_history
                 WHERE workspace_id = prism_studio.current_workspace() AND app_id = @app AND state = 'applied'
                 ORDER BY coalesce(decided_at, requested_at) DESC, id DESC OFFSET @offset LIMIT @limit
                """);
            read.Parameters.AddWithValue("app", found.Value!.App.Id);
            read.Parameters.AddWithValue("offset", offset);
            read.Parameters.AddWithValue("limit", limit + 1);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                rows.Add((reader.GetGuid(0), reader.IsDBNull(1) ? null : reader.GetInt32(1), reader.GetInt32(2), reader.GetGuid(3), reader.GetFieldValue<DateTimeOffset>(4),
                    reader.IsDBNull(5) ? null : reader.GetGuid(5), reader.IsDBNull(6) ? null : reader.GetString(6)));
            }
        }

        var names = await NamesAsync([.. rows.Select(r => r.By), .. rows.Where(r => r.Approver is not null).Select(r => r.Approver!.Value)], ct);
        var items = rows.Take(limit).Select(r => new LiveHistoryView
        {
            Id = r.Id,
            Version = r.To,
            From = r.From,
            At = r.At,
            By = Person(r.By, names),
            ApprovedBy = r.Approver is { } approver && approver != r.By ? Person(approver, names) : null,
            Reason = r.Reason,
        }).ToList();
        return new Kernel.Paging.Page<LiveHistoryView>(items, rows.Count > limit ? (offset + limit).ToString(CultureInfo.InvariantCulture) : null);
    }

    /// <inheritdoc />
    public async ValueTask<bool> HoldsAsync(Guid id, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(context.RequireWorkspace(), ct);
        await using var read = tx.Command("SELECT EXISTS (SELECT 1 FROM prism_studio.app_live_history WHERE id = @id)");
        read.Parameters.AddWithValue("id", id);
        return (bool)(await read.ExecuteScalarAsync(ct))!;
    }

    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<PendingChange>> ListAsync(CancellationToken ct)
    {
        var changes = new List<PendingChange>();
        await using (var tx = await source.BeginForAsync(context.RequireWorkspace(), ct))
        {
            await using var read = tx.Command($"""
                {PendingSelect} WHERE h.workspace_id = prism_studio.current_workspace() AND h.state = 'pending' ORDER BY h.requested_at
                """);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                changes.Add(Pending(reader).Change);
            }
        }

        var listed = new List<PendingChange>();
        foreach (var change in changes)
        {
            listed.Add(await WithRightsAsync(change, ct));
        }

        return listed;
    }

    /// <inheritdoc />
    public async ValueTask<Result<PendingChange>> DecideAsync(Guid id, bool approve, string? comment, CancellationToken ct)
    {
        var principal = context.RequirePrincipal();
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        (PendingChange Change, Guid App, int To, Guid By, string? Reason)? row;
        await using (var read = tx.Command($"{PendingSelect} WHERE h.id = @id AND h.state = 'pending' FOR UPDATE OF h"))
        {
            read.Parameters.AddWithValue("id", id);
            await using var reader = await read.ExecuteReaderAsync(ct);
            row = await reader.ReadAsync(ct) ? Pending(reader) : null;
        }

        if (row is not { } pending)
        {
            return StudioErrors.Create(StudioErrors.InboxAlreadyDecided, "The change was decided already, or there is no such change.");
        }

        var change = await WithRightsAsync(pending.Change, ct);
        if (pending.By == AppRecords.PersonOf(principal))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "The person who asked for a live version may not approve it.");
        }

        if (!change.CanDecide)
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an approver of the workspace's publishing rules decides a live version.");
        }

        var now = AppRecords.Micro(time.GetUtcNow());
        if (!approve)
        {
            await using (var refuse = tx.Command("UPDATE prism_studio.app_live_history SET state = 'refused', decided_by = @by, decided_at = @at WHERE id = @id"))
            {
                refuse.Parameters.AddWithValue("id", id);
                refuse.Parameters.AddWithValue("by", AppRecords.PersonOf(principal));
                refuse.Parameters.AddWithValue("at", now);
                await refuse.ExecuteNonQueryAsync(ct);
            }

            await AppRecords.AuditAsync(tx, principal, RefusedAction, pending.App, Details(change.Request, pending.To, "by", change.RequestedBy, principal), now, ct);
            await tx.CommitAsync(ct);
            return change with { CanDecide = false };
        }

        // Applied by the approver, as it is now: the version and the gates are checked again, against the version live at this moment.
        var record = await AppRecords.FindAsync(tx, pending.App.ToString(), ct, forUpdate: true);
        if (record is null)
        {
            return StudioErrors.Create(StudioErrors.NotFound, "There is no such app.");
        }

        var check = await CheckAsync(record, pending.To, ct);
        if (check is not null)
        {
            return check;
        }

        var applied = await ApplyAsync(tx, record.App, pending.To, record.App.LiveVersion, null, pending.By, principal, AppRecords.PersonOf(principal), pending.Reason, id, ct);
        if (!applied.IsSuccess)
        {
            return applied.Error!;
        }

        await tx.CommitAsync(ct);
        return change with { CanDecide = false };
    }

    /// <inheritdoc />
    public async ValueTask<Result<IReadOnlyList<PublicationLiveApp>>> FindAsync(Guid design, IReadOnlyList<string> apps, PublicationLiveRequester? requester, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(apps);
        var found = new List<PublicationLiveApp>();
        foreach (var key in apps)
        {
            AppRecord? record;
            if (requester is null)
            {
                var required = await AppRecords.RequireAsync(source, context, permissions, key, Permission.SetLive, ct);
                if (!required.IsSuccess)
                {
                    return Named(required.Error!, key);
                }

                record = required.Value!;
            }
            else
            {
                // Asked by a person who was allowed to ask, and applied by the approver: as a pending change of a live version is.
                record = await AppRecords.FindAsync(source, context.RequireWorkspace(), key, ct);
                if (record is null)
                {
                    return Named(StudioErrors.Create(StudioErrors.NotFound, "There is no such app."), key);
                }
            }

            if (record.App.DesignId != design)
            {
                return AppRecords.Field("setLive", $"The app '{record.App.Slug}' serves another design than the one published.", "other_design");
            }

            if (found.All(f => f.Id != record.App.Id))
            {
                found.Add(new PublicationLiveApp(record.App.Id, record.App.Slug, record.Gates.Count > 0));
            }
        }

        return found;
    }

    /// <inheritdoc />
    public async ValueTask<Error?> GatesAsync(IReadOnlyList<PublicationLiveApp> apps, int version, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(apps);
        foreach (var app in apps.Where(a => a.Gated))
        {
            var record = await AppRecords.FindAsync(source, context.RequireWorkspace(), app.Id.ToString(), ct);
            if (record is not null && await GateAsync(record, version, ct) is { } refused)
            {
                return refused;
            }
        }

        return null;
    }

    /// <inheritdoc />
    public async ValueTask<Result<IReadOnlyList<PublicationLiveChange>>> ApplyAsync(System.Data.Common.DbTransaction transaction, Guid design, IReadOnlyList<PublicationLiveApp> apps,
        int version, string? reason, PublicationLiveRequester? requester, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(transaction);
        ArgumentNullException.ThrowIfNull(apps);

        // The publication's transaction, which the publication commits and disposes: this view of it is not disposed here.
        var tx = new StudioTransaction((NpgsqlConnection)transaction.Connection!, (NpgsqlTransaction)transaction);
        var principal = context.RequirePrincipal();
        var actor = AppRecords.PersonOf(principal);
        var requestedBy = requester is null ? actor : AppRecords.PersonOf(principal with { Subject = requester.RequestedBy });
        Guid? approver = requester is null ? null : actor;
        var changes = new List<PublicationLiveChange>();

        // In identifier order, so that two publications that name the same apps cannot deadlock.
        foreach (var app in apps.OrderBy(a => a.Id))
        {
            var record = await AppRecords.FindAsync(tx, app.Id.ToString(), ct, forUpdate: true);
            if (record is null || record.App.DesignId != design)
            {
                return Named(StudioErrors.Create(StudioErrors.NotFound, "There is no such app."), app.Slug);
            }

            // An app whose gate was set since the check takes no version that no run of its sets has passed.
            if (!app.Gated && record.Gates.Count > 0 && await GateAsync(record, version, ct) is { } refused)
            {
                return refused;
            }

            var from = record.App.LiveVersion;
            if (from != version || record.App.Settings.TryGetProperty("entry", out _))
            {
                var applied = await ApplyAsync(tx, record.App, version, from, null, requestedBy, principal, approver, reason, null, ct);
                if (!applied.IsSuccess)
                {
                    return applied.Error!;
                }
            }

            changes.Add(new PublicationLiveChange(record.App.Id, record.App.Slug, version, from));
        }

        return changes;
    }

    private static Error Named(Error error, string app) => error with { Details = new Dictionary<string, string>(error.Details) { ["app"] = app } };

    private const string PendingSelect = """
        SELECT h.id, h.app_id, h.from_version, h.to_version, h.requested_by, h.requested_at, h.reason, a.slug, a.name, d.slug, s.slug
          FROM prism_studio.app_live_history h
          JOIN prism_studio.apps a ON a.id = h.app_id
          LEFT JOIN prism_studio.designs d ON d.id = a.design_id
          LEFT JOIN prism_studio.solutions s ON s.id = d.solution_id
        """;

    private static (PendingChange Change, Guid App, int To, Guid By, string? Reason) Pending(NpgsqlDataReader reader)
    {
        var by = reader.GetGuid(4);
        var from = reader.IsDBNull(2) ? (int?)null : reader.GetInt32(2);
        var reason = reader.IsDBNull(6) ? null : reader.GetString(6);
        var change = new PendingChange(reader.GetGuid(0), PendingKind, reader.IsDBNull(10) ? string.Empty : reader.GetString(10), reader.IsDBNull(9) ? string.Empty : reader.GetString(9),
            $"user:{by:D}", reader.GetFieldValue<DateTimeOffset>(5))
        {
            Request = JsonSerializer.SerializeToElement(new { app = reader.GetString(7), appName = reader.GetString(8), version = reader.GetInt32(3), from, reason }, Web),
        };
        return (change, reader.GetGuid(1), reader.GetInt32(3), by, reason);
    }

    private async Task<PendingChange> WithRightsAsync(PendingChange change, CancellationToken ct)
    {
        var principal = context.RequirePrincipal();
        var approvers = (await policies.GetEffectiveAsync(ct)).Publishing.Approvers;
        var asked = change.RequestedBy == principal.Subject || change.RequestedBy == $"user:{AppRecords.PersonOf(principal):D}";
        var may = !asked && (approvers.Count == 0 ? context.Holds(Permission.SetLive) : approvers.Contains(principal.Subject) || principal.Groups.Any(approvers.Contains));
        return change with { Approvers = approvers, CanDecide = may };
    }

    // The version must be one of the design's, and every evaluation set the app names must have passed its latest run against it.
    private async Task<Error?> CheckAsync(AppRecord record, int version, CancellationToken ct)
    {
        // A search app's version is a context layer's, which has no entry artefact: its layer is what it serves (T10.6).
        var exists = record.App.Kind == AppKind.Search && layers is not null
            ? await layers.ReadAsync(record.App.Workspace, record.App.DesignId, version, ct) is not null
            : await versions.EntryAsync(record.App.Workspace, record.App.DesignId, version, ct) is not null;
        if (!exists)
        {
            return StudioErrors.Create(StudioErrors.AppVersionUnknown, $"The design of the app '{record.App.Slug}' has no version {version}.") with
            {
                Details = new Dictionary<string, string> { ["version"] = version.ToString(CultureInfo.InvariantCulture) },
            };
        }

        return await GateAsync(record, version, ct);
    }

    // Every evaluation set the app names must have passed its latest run against the version.
    private async Task<Error?> GateAsync(AppRecord record, int version, CancellationToken ct)
    {
        foreach (var set in record.Gates)
        {
            var outcome = await evaluations.LatestAsync(record.App.Workspace, set, record.App.Id, version, ct);
            if (outcome is not { Passed: true })
            {
                var details = new Dictionary<string, string>
                {
                    ["app"] = record.App.Slug,
                    ["set"] = set.ToString("D"),
                    ["version"] = version.ToString(CultureInfo.InvariantCulture),
                    ["result"] = outcome?.Result ?? "missing",
                };
                if (outcome?.Run is { } run)
                {
                    details["run"] = run;
                }

                return StudioErrors.Create(StudioErrors.AppGateFailed,
                    outcome is null ? $"The evaluation set {set:D} has no run against version {version}." : $"The latest run of the evaluation set {set:D} against version {version} failed: {outcome.Result}.")
                    with
                { Details = details };
            }
        }

        return null;
    }

    // A change that waits: older waiting changes of the app are withdrawn, so that one waits at a time.
    private async Task<PendingLiveView> RequestAsync(AppRecord record, int version, string? reason, Principal principal, CancellationToken ct)
    {
        var now = AppRecords.Micro(time.GetUtcNow());
        var id = Guid.CreateVersion7(now);
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        await using (var withdraw = tx.Command("""
            UPDATE prism_studio.app_live_history SET state = 'withdrawn', decided_by = @by, decided_at = @at WHERE app_id = @app AND state = 'pending'
            """))
        {
            withdraw.Parameters.AddWithValue("app", record.App.Id);
            withdraw.Parameters.AddWithValue("by", AppRecords.PersonOf(principal));
            withdraw.Parameters.AddWithValue("at", now);
            await withdraw.ExecuteNonQueryAsync(ct);
        }

        await InsertHistoryAsync(tx, id, record.App, record.App.LiveVersion, version, "pending", AppRecords.PersonOf(principal), now, null, reason, ct);
        await AppRecords.AuditAsync(tx, principal, RequestedAction, record.App.Id, new Dictionary<string, string>
        {
            ["from"] = record.App.LiveVersion?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ["to"] = version.ToString(CultureInfo.InvariantCulture),
            ["by"] = principal.Subject,
        }, now, ct);
        await tx.CommitAsync(ct);
        return new PendingLiveView
        {
            Id = id,
            App = record.App.Slug,
            Version = version,
            From = record.App.LiveVersion,
            Reason = reason,
            RequestedBy = principal.Subject,
            RequestedAt = now,
            InboxItem = $"st:{id:D}",
        };
    }

    // The compare-and-set, the history, the audit record and the event, in the caller's transaction.
    private async Task<Result<bool>> ApplyAsync(StudioTransaction tx, App app, int version, int? from, DateTimeOffset? expectedAt, Guid requestedBy, Principal actor,
        Guid? approver, string? reason, Guid? pending, CancellationToken ct)
    {
        var now = AppRecords.Micro(time.GetUtcNow());
        await using (var update = tx.Command($"""
            UPDATE prism_studio.apps SET live_version = @to, settings = settings - 'entry', updated_at = @now
             WHERE id = @id AND live_version IS NOT DISTINCT FROM @from{(expectedAt is null ? string.Empty : " AND updated_at = @expected")}
            """))
        {
            update.Parameters.AddWithValue("id", app.Id);
            update.Parameters.AddWithValue("to", version);
            update.Parameters.AddWithValue("now", now);
            update.Parameters.Add(new NpgsqlParameter("from", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)from ?? DBNull.Value });
            if (expectedAt is { } expected)
            {
                update.Parameters.AddWithValue("expected", expected);
            }

            if (await update.ExecuteNonQueryAsync(ct) != 1)
            {
                await tx.Transaction.RollbackAsync(ct);
                var current = await AppRecords.FindAsync(source, app.Workspace, app.Id.ToString(), ct);
                return current is null ? StudioErrors.Create(StudioErrors.NotFound, "There is no such app.") : Changed(current);
            }
        }

        if (pending is { } id)
        {
            await using var decide = tx.Command("""
                UPDATE prism_studio.app_live_history SET state = 'applied', from_version = @from, decided_by = @by, decided_at = @at WHERE id = @id
                """);
            decide.Parameters.AddWithValue("id", id);
            decide.Parameters.Add(new NpgsqlParameter("from", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)from ?? DBNull.Value });
            decide.Parameters.AddWithValue("by", approver!.Value);
            decide.Parameters.AddWithValue("at", now);
            await decide.ExecuteNonQueryAsync(ct);
        }
        else
        {
            await InsertHistoryAsync(tx, Guid.CreateVersion7(now), app, from, version, "applied", requestedBy, now, approver, reason, ct);
        }

        var by = $"user:{requestedBy:D}";
        var details = new Dictionary<string, string>
        {
            ["from"] = from?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
            ["to"] = version.ToString(CultureInfo.InvariantCulture),
            ["by"] = approver is null ? actor.Subject : by,
        };
        if (approver is not null)
        {
            details["approver"] = actor.Subject;
        }

        await AppRecords.AuditAsync(tx, actor, ChangedEvent, app.Id, details, now, ct);
        await outbox.WriteAsync(tx, ChangedEvent, JsonSerializer.SerializeToElement(new
        {
            app = app.Id,
            slug = app.Slug,
            design = app.DesignId,
            from,
            to = version,
            by = details["by"],
            approver = approver is null ? null : actor.Subject,
            at = now,
        }, Web), System.Diagnostics.Activity.Current?.Id, ct);
        return true;
    }

    private static async Task InsertHistoryAsync(StudioTransaction tx, Guid id, App app, int? from, int to, string state, Guid by, DateTimeOffset at, Guid? decidedBy, string? reason,
        CancellationToken ct)
    {
        await using var insert = tx.Command("""
            INSERT INTO prism_studio.app_live_history (id, workspace_id, app_id, from_version, to_version, state, requested_by, requested_at, decided_by, decided_at, reason)
            VALUES (@id, @w, @app, @from, @to, @state, @by, @at, @decided, @decided_at, @reason)
            """);
        insert.Parameters.AddWithValue("id", id);
        insert.Parameters.AddWithValue("w", app.Workspace.Value);
        insert.Parameters.AddWithValue("app", app.Id);
        insert.Parameters.Add(new NpgsqlParameter("from", NpgsqlTypes.NpgsqlDbType.Integer) { Value = (object?)from ?? DBNull.Value });
        insert.Parameters.AddWithValue("to", to);
        insert.Parameters.AddWithValue("state", state);
        insert.Parameters.AddWithValue("by", by);
        insert.Parameters.AddWithValue("at", at);
        insert.Parameters.Add(new NpgsqlParameter("decided", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)decidedBy ?? DBNull.Value });
        insert.Parameters.Add(new NpgsqlParameter("decided_at", NpgsqlTypes.NpgsqlDbType.TimestampTz) { Value = decidedBy is null ? DBNull.Value : at });
        insert.Parameters.Add(new NpgsqlParameter("reason", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)reason ?? DBNull.Value });
        await insert.ExecuteNonQueryAsync(ct);
    }

    private static Error Changed(AppRecord current) =>
        new Error(ChangedCode, "The app's live version was changed by someone else: read it again and repeat the change.", ErrorKind.PreconditionFailed)
        {
            Details = new Dictionary<string, string>
            {
                ["liveVersion"] = current.App.LiveVersion?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                ["etag"] = current.Etag,
            },
        };

    private static Dictionary<string, string> Details(JsonElement? request, int to, string byKey, string by, Principal approver)
    {
        var from = request is { } r && r.TryGetProperty("from", out var f) && f.ValueKind == JsonValueKind.Number ? f.GetInt32().ToString(CultureInfo.InvariantCulture) : string.Empty;
        return new Dictionary<string, string> { ["from"] = from, ["to"] = to.ToString(CultureInfo.InvariantCulture), [byKey] = by, ["approver"] = approver.Subject };
    }

    private async Task<IReadOnlyDictionary<Guid, DirectoryPerson>> NamesAsync(IReadOnlyCollection<Guid> people, CancellationToken ct) =>
        directory is null || people.Count == 0 ? new Dictionary<Guid, DirectoryPerson>() : await directory.FindAsync([.. people.Distinct()], ct);

    private static AppPersonView Person(Guid id, IReadOnlyDictionary<Guid, DirectoryPerson> names) =>
        new(id.ToString("D"), names.TryGetValue(id, out var person) ? person.Name : "Someone");
}
