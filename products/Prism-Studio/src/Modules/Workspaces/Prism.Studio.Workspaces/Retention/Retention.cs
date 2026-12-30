using System.Diagnostics;
using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Workspaces.Retention;

/// <summary>The deployment's bounds on a workspace's retention (L11, section 3): the longest each kind may be kept, which also says when a
/// monthly partition holds nothing any workspace still keeps.</summary>
public sealed class RetentionBounds
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Prism:Studio:Retention";

    /// <summary>The most days any kind is kept; a workspace's setting above it is refused.</summary>
    public int MaxDays { get; set; } = 3650;

    /// <summary>How long delivered audit records are kept in the outbox once the audit store has them.</summary>
    public int DeliveredAuditDays { get; set; } = 7;

    /// <summary>How long a rate counter's window is kept after it closes.</summary>
    public int RateCounterDays { get; set; } = 2;
}

/// <summary>The workspace's retention as the client reads and writes it.</summary>
public sealed record RetentionView
{
    /// <summary>Run links, and the runs the components keep with them.</summary>
    public int? RunsDays { get; init; }

    /// <summary>Sessions no run holds.</summary>
    public int? SessionsDays { get; init; }

    /// <summary>The messages of a session.</summary>
    public int? TranscriptsDays { get; init; }

    /// <summary>Uploaded files.</summary>
    public int? UploadsDays { get; init; }

    /// <summary>The saved revisions of drafts.</summary>
    public int? DraftHistoryDays { get; init; }

    /// <summary>The calls of webhooks.</summary>
    public int? WebhookCallsDays { get; init; }

    /// <summary>Published versions nothing refers to.</summary>
    public int? VersionsDays { get; init; }

    /// <summary>The settings it states.</summary>
    public RetentionSettings ToSettings() => new()
    {
        RunsDays = RunsDays,
        SessionsDays = SessionsDays,
        TranscriptsDays = TranscriptsDays,
        UploadsDays = UploadsDays,
        DraftHistoryDays = DraftHistoryDays,
        WebhookCallsDays = WebhookCallsDays,
        VersionsDays = VersionsDays,
    };

    /// <summary>The view of settings.</summary>
    public static RetentionView Of(RetentionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new()
        {
            RunsDays = settings.RunsDays,
            SessionsDays = settings.SessionsDays,
            TranscriptsDays = settings.TranscriptsDays,
            UploadsDays = settings.UploadsDays,
            DraftHistoryDays = settings.DraftHistoryDays,
            WebhookCallsDays = settings.WebhookCallsDays,
            VersionsDays = settings.VersionsDays,
        };
    }
}

/// <summary>The workspaces' retention in <c>workspace_retention</c>.</summary>
public sealed class RetentionStore(StudioDataSource source, SystemScope system)
{
    private const string Columns = "runs_days, sessions_days, transcripts_days, uploads_days, draft_history_days, webhook_calls_days, versions_days";

    /// <summary>A workspace's settings; all null when it has never saved any.</summary>
    public async ValueTask<RetentionSettings> GetAsync(WorkspaceId workspace, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command($"SELECT {Columns} FROM prism_studio.workspace_retention WHERE workspace_id = @w");
        read.Parameters.AddWithValue("w", workspace.Value);
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? Read(reader, 0) : new RetentionSettings();
    }

    /// <summary>Saves a workspace's settings.</summary>
    public async ValueTask SetAsync(WorkspaceId workspace, RetentionSettings settings, DateTimeOffset at, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var upsert = tx.Command($"""
            INSERT INTO prism_studio.workspace_retention (workspace_id, {Columns}, updated_at) VALUES (@w, @runs, @sessions, @transcripts, @uploads, @drafts, @webhooks, @versions, @at)
            ON CONFLICT (workspace_id) DO UPDATE SET runs_days = excluded.runs_days, sessions_days = excluded.sessions_days, transcripts_days = excluded.transcripts_days,
                uploads_days = excluded.uploads_days, draft_history_days = excluded.draft_history_days, webhook_calls_days = excluded.webhook_calls_days,
                versions_days = excluded.versions_days, updated_at = excluded.updated_at
            """);
        upsert.Parameters.AddWithValue("w", workspace.Value);
        upsert.Parameters.AddWithValue("runs", (object?)settings.RunsDays ?? DBNull.Value);
        upsert.Parameters.AddWithValue("sessions", (object?)settings.SessionsDays ?? DBNull.Value);
        upsert.Parameters.AddWithValue("transcripts", (object?)settings.TranscriptsDays ?? DBNull.Value);
        upsert.Parameters.AddWithValue("uploads", (object?)settings.UploadsDays ?? DBNull.Value);
        upsert.Parameters.AddWithValue("drafts", (object?)settings.DraftHistoryDays ?? DBNull.Value);
        upsert.Parameters.AddWithValue("webhooks", (object?)settings.WebhookCallsDays ?? DBNull.Value);
        upsert.Parameters.AddWithValue("versions", (object?)settings.VersionsDays ?? DBNull.Value);
        upsert.Parameters.AddWithValue("at", at);
        await upsert.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Every workspace that keeps something for a number of days, with its settings.</summary>
    public async ValueTask<IReadOnlyList<(WorkspaceId Workspace, RetentionSettings Settings)>> ListAsync(CancellationToken ct)
    {
        var found = new List<(WorkspaceId, RetentionSettings)>();
        using (system.Begin("retention"))
        {
            await using var tx = await source.BeginAsync(ct);
            await using var read = tx.Command($"SELECT workspace_id, {Columns} FROM prism_studio.workspace_retention ORDER BY workspace_id");
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                found.Add((new WorkspaceId(reader.GetString(0)), Read(reader, 1)));
            }
        }

        return found;
    }

    private static RetentionSettings Read(Npgsql.NpgsqlDataReader reader, int first)
    {
        int? At(int i) => reader.IsDBNull(first + i) ? null : reader.GetInt32(first + i);
        return new RetentionSettings
        {
            RunsDays = At(0),
            SessionsDays = At(1),
            TranscriptsDays = At(2),
            UploadsDays = At(3),
            DraftHistoryDays = At(4),
            WebhookCallsDays = At(5),
            VersionsDays = At(6),
        };
    }
}

/// <summary>The workspace's retention settings (T11.6; design 08, section 2.1: <c>GET, PUT /retention</c>): read and changed by an administrator,
/// within the deployment's bounds, recorded as <c>studio.retention.changed</c>, and projected to Prism-Agents so that the components keep runs and
/// sessions as long as Studio keeps their links.</summary>
public sealed class RetentionService(RetentionStore store, IWorkspaceContext workspace, IOptions<RetentionBounds> bounds, TimeProvider time, IStudioAuditor audit,
    IEnumerable<IProjectionNotifier> projection)
{
    /// <summary>The workspace's settings.</summary>
    public async Task<Result<RetentionView>> GetAsync(CancellationToken ct)
    {
        if (Refused() is { } refused)
        {
            return refused;
        }

        return RetentionView.Of(await store.GetAsync(workspace.RequireWorkspace(), ct));
    }

    /// <summary>Changes the workspace's settings.</summary>
    public async Task<Result<RetentionView>> SetAsync(RetentionView? body, CancellationToken ct)
    {
        if (Check(body) is { } refused)
        {
            return refused;
        }

        // The check refuses a missing body.
        ArgumentNullException.ThrowIfNull(body);

        var settings = body.ToSettings();
        var ws = workspace.RequireWorkspace();
        await store.SetAsync(ws, settings, time.GetUtcNow(), ct);
        var (kind, actor) = AuditActors.Of(workspace.RequirePrincipal());
        await audit.RecordAsync(ws, new AuditEntry(kind, actor, "studio.retention.changed", "workspace", ws.Value, "success", time.GetUtcNow())
        {
            Details = Fields(settings).ToDictionary(f => f.Field, f => f.Days?.ToString(CultureInfo.InvariantCulture) ?? "kept"),
            TraceId = Activity.Current?.TraceId.ToString(),
        }, ct);
        foreach (var notifier in projection)
        {
            await notifier.ChangedAsync(ws, ["agents"], ct);
        }

        return RetentionView.Of(settings);
    }

    /// <summary>Why the caller may not set a retention, without setting it: who they are and the deployment's bounds, as <see cref="SetAsync"/>
    /// refuses them. Null when it would be set.</summary>
    public Error? Check(RetentionView? body)
    {
        if (Refused() is { } refused)
        {
            return refused;
        }

        if (body is null)
        {
            return Invalid("body", "The retention is an object of days.");
        }

        foreach (var (field, days) in Fields(body.ToSettings()))
        {
            if (days is { } value && (value < 1 || value > bounds.Value.MaxDays))
            {
                return Invalid(field, $"{field} is a number of days from 1 to {bounds.Value.MaxDays}, or null to keep until deleted.");
            }
        }

        return null;
    }

    /// <summary>Each setting with its field's name.</summary>
    public static IEnumerable<(string Field, int? Days)> Fields(RetentionSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        yield return ("runsDays", settings.RunsDays);
        yield return ("sessionsDays", settings.SessionsDays);
        yield return ("transcriptsDays", settings.TranscriptsDays);
        yield return ("uploadsDays", settings.UploadsDays);
        yield return ("draftHistoryDays", settings.DraftHistoryDays);
        yield return ("webhookCallsDays", settings.WebhookCallsDays);
        yield return ("versionsDays", settings.VersionsDays);
    }

    private Error? Refused() => workspace.Holds(Permission.ManagePolicy) ? null
        : StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner reads and changes the retention.");

    private static Error Invalid(string field, string message) =>
        new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };
}

/// <summary>The routes of the workspace's retention and of a person's requests.</summary>
public sealed class RetentionEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        var retention = endpoints.MapWorkspaceGroup("retention", "Workspaces");
        retention.MapGet("/", async (RetentionService service, CancellationToken ct) => (await service.GetAsync(ct)).ToHttpResult())
            .WithName("GetRetention").WithSummary("How long the workspace keeps what it leaves behind.")
            .Produces<RetentionView>().ProducesProblem(StatusCodes.Status403Forbidden);
        retention.MapPut("/", async (RetentionService service, [FromBody] RetentionView? body, CancellationToken ct) => (await service.SetAsync(body, ct)).ToHttpResult())
            .WithName("SetRetention").WithSummary("Changes how long the workspace keeps what it leaves behind.")
            .Produces<RetentionView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);

        var privacy = endpoints.MapWorkspaceGroup("privacy/requests", "Workspaces");
        privacy.MapPost("/", async (PrivacyService service, IWorkspaceContext context, [FromBody] PrivacyRequestBody? body, CancellationToken ct) =>
            {
                var made = await service.RequestAsync(body, ct);
                return made.IsSuccess
                    ? Results.Accepted($"/api/v1/workspaces/{context.RequireWorkspace().Value}/operations/{made.Value!.Id:D}", made.Value)
                    : made.Error!.ToProblem();
            })
            .WithName("RequestPrivacy").WithSummary("Exports or deletes a person's data across Studio and every component, as an operation.")
            .Produces<PrivacyRequestView>(StatusCodes.Status202Accepted).ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
        privacy.MapGet("/", async (PrivacyService service, string? subject, string? cursor, int? limit, CancellationToken ct) =>
                (await service.ListAsync(subject, cursor, Math.Clamp(limit ?? 50, 1, 200), ct)).ToHttpResult())
            .WithName("ListPrivacyRequests").WithSummary("People's requests, the newest first: each with its kind, its subject, its state, who asked and when.")
            .Produces<Prism.Studio.Kernel.Paging.Page<PrivacyRequestView>>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
        privacy.MapGet("/{id:guid}", async (PrivacyService service, Guid id, CancellationToken ct) => (await service.GetAsync(id, ct)).ToHttpResult())
            .WithName("GetPrivacyRequest").WithSummary("A person's request: its state, what each part did and, for an export, what it holds.")
            .Produces<PrivacyRequestView>().ProducesProblem(StatusCodes.Status403Forbidden).ProducesProblem(StatusCodes.Status404NotFound);
    }
}

/// <summary>The leased work <c>retention</c> (T11.6; L11, section 3), hourly: each workspace's kinds removed by its settings through the modules'
/// parts; delivered audit records and closed rate counters by the deployment's bounds; and the monthly partitions of messages and run links that
/// hold nothing the longest retention keeps, dropped.</summary>
public sealed partial class RetentionWork(ILeaseStore leases, RetentionStore store, IEnumerable<IRetentionParticipant> participants, StudioDataSource source,
    SystemScope system, IOptions<RetentionBounds> bounds, TimeProvider time, ILogger<RetentionWork> logger) : BackgroundService
{
    /// <summary>The lease the work runs under.</summary>
    public const string Lease = "retention";

    /// <summary>How often it runs.</summary>
    public static readonly TimeSpan Interval = TimeSpan.FromHours(1);

    private readonly string _holder = $"{Environment.MachineName}/{Guid.NewGuid():N}";

    /// <summary>Runs once: the rows each part removed, by part, and the partitions dropped under <c>partitions</c>.</summary>
    public async Task<IReadOnlyDictionary<string, int>> RunOnceAsync(CancellationToken ct)
    {
        var removed = new Dictionary<string, int>(StringComparer.Ordinal);
        var now = time.GetUtcNow();
        foreach (var (workspace, settings) in await store.ListAsync(ct))
        {
            using var scope = WorkspaceScope.Begin(workspace);
            foreach (var participant in participants)
            {
                try
                {
                    removed[participant.Name] = removed.GetValueOrDefault(participant.Name) + await participant.ApplyAsync(workspace, settings, now, ct);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    LogPartFailed(logger, participant.Name, workspace.Value, exception.GetType().Name);
                }
            }
        }

        using (system.Begin("retention"))
        {
            await using var tx = await source.BeginAsync(ct);
            await using (var audit = tx.Command("DELETE FROM prism_studio.audit_outbox WHERE delivered_at IS NOT NULL AND delivered_at < @before"))
            {
                audit.Parameters.AddWithValue("before", now.AddDays(-bounds.Value.DeliveredAuditDays));
                removed["audit"] = await audit.ExecuteNonQueryAsync(ct);
            }

            await using (var counters = tx.Command("DELETE FROM prism_studio.rate_counters WHERE window_start < @before"))
            {
                counters.Parameters.AddWithValue("before", now.AddDays(-bounds.Value.RateCounterDays));
                removed["rate-counters"] = await counters.ExecuteNonQueryAsync(ct);
            }

            // A month is dropped once its last day is older than the longest any workspace may keep a run or a transcript.
            var before = DateOnly.FromDateTime(now.UtcDateTime).AddDays(-bounds.Value.MaxDays);
            var dropped = 0;
            foreach (var table in (string[])["messages", "run_links"])
            {
                await using var drop = tx.Command("SELECT prism_studio.drop_month_partitions(@t, @before)");
                drop.Parameters.AddWithValue("t", table);
                drop.Parameters.AddWithValue("before", before);
                dropped += Convert.ToInt32(await drop.ExecuteScalarAsync(ct), CultureInfo.InvariantCulture);
            }

            removed["partitions"] = dropped;
            await tx.CommitAsync(ct);
        }

        return removed;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await leases.TryAcquireAsync(Lease, _holder, TimeSpan.FromMinutes(30), stoppingToken))
                {
                    try
                    {
                        var removed = await RunOnceAsync(stoppingToken);
                        LogRan(logger, removed.Values.Sum());
                    }
                    finally
                    {
                        await leases.ReleaseAsync(Lease, _holder, CancellationToken.None);
                    }
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception.GetType().Name);
            }

            await Task.Delay(Interval, time, stoppingToken);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Information, Message = "The retention removed {Count} rows.")]
    private static partial void LogRan(ILogger logger, int count);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The retention's part {Part} failed in {Workspace} ({Error}); the next run tries again.")]
    private static partial void LogPartFailed(ILogger logger, string part, string workspace, string error);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "The retention failed ({Error}); the next run tries again.")]
    private static partial void LogFailed(ILogger logger, string error);
}
