using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Studio.Infrastructure.Audit;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Operations;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Planes;
using Prism.Studio.Stores.PostgreSql;

namespace Prism.Studio.Workspaces.Retention;

/// <summary>The body of <c>POST /privacy/requests</c>.</summary>
public sealed record PrivacyRequestBody
{
    /// <summary>The person: <c>user:&lt;id&gt;</c>, or a visitor's identifier.</summary>
    public string? Subject { get; init; }

    /// <summary><c>export</c> or <c>delete</c>.</summary>
    public string? Kind { get; init; }
}

/// <summary>A person's request and what each part did.</summary>
public sealed record PrivacyRequestView(Guid Id, string Subject, string Kind, string State, DateTimeOffset CreatedAt)
{
    /// <summary>What each part removed or exported.</summary>
    public IReadOnlyList<PrivacyPart> Report { get; init; } = [];

    /// <summary>What an export holds, by part.</summary>
    public JsonElement? Export { get; init; }

    /// <summary>Why it failed.</summary>
    public string? Error { get; init; }

    /// <summary>When it ended.</summary>
    public DateTimeOffset? CompletedAt { get; init; }

    /// <summary>Who asked: the subject of the administrator, or <c>system:privacy</c> for the erasure a deleted account starts.</summary>
    public string? RequestedBy { get; init; }
}

/// <summary>The requests in <c>privacy_requests</c>.</summary>
public sealed class PrivacyStore(StudioDataSource source)
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <summary>Records a request, queued.</summary>
    public async ValueTask AddAsync(WorkspaceId workspace, PrivacyRequestView request, string requestedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var insert = tx.Command("""
            INSERT INTO prism_studio.privacy_requests (id, workspace_id, subject, kind, state, requested_by, created_at) VALUES (@id, @w, @subject, @kind, @state, @by, @at)
            """);
        insert.Parameters.AddWithValue("id", request.Id);
        insert.Parameters.AddWithValue("w", workspace.Value);
        insert.Parameters.AddWithValue("subject", request.Subject);
        insert.Parameters.AddWithValue("kind", request.Kind);
        insert.Parameters.AddWithValue("state", request.State);
        insert.Parameters.AddWithValue("by", requestedBy);
        insert.Parameters.AddWithValue("at", request.CreatedAt);
        await insert.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>Records a request, queued, unless a request of its identifier is recorded already; true when this call recorded it.</summary>
    public async ValueTask<bool> AddOnceAsync(WorkspaceId workspace, PrivacyRequestView request, string requestedBy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var insert = tx.Command("""
            INSERT INTO prism_studio.privacy_requests (id, workspace_id, subject, kind, state, requested_by, created_at) VALUES (@id, @w, @subject, @kind, @state, @by, @at)
            ON CONFLICT (id) DO NOTHING
            """);
        insert.Parameters.AddWithValue("id", request.Id);
        insert.Parameters.AddWithValue("w", workspace.Value);
        insert.Parameters.AddWithValue("subject", request.Subject);
        insert.Parameters.AddWithValue("kind", request.Kind);
        insert.Parameters.AddWithValue("state", request.State);
        insert.Parameters.AddWithValue("by", requestedBy);
        insert.Parameters.AddWithValue("at", request.CreatedAt);
        var added = await insert.ExecuteNonQueryAsync(ct) == 1;
        await tx.CommitAsync(ct);
        return added;
    }

    /// <summary>Whether a job of the privacy queue for the request waits or runs.</summary>
    public async ValueTask<bool> HasPendingJobAsync(WorkspaceId workspace, Guid id, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT EXISTS (SELECT 1 FROM prism_studio.jobs WHERE workspace_id = @w AND queue = @queue AND state IN ('ready', 'leased') AND payload->>'request' = @id)
            """);
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("queue", PrivacyWorker.Queue);
        read.Parameters.AddWithValue("id", id.ToString("D"));
        return (bool)(await read.ExecuteScalarAsync(ct))!;
    }

    /// <summary>A request of the workspace.</summary>
    public async ValueTask<PrivacyRequestView?> FindAsync(WorkspaceId workspace, Guid id, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT subject, kind, state, report, export, error, created_at, completed_at, requested_by FROM prism_studio.privacy_requests WHERE workspace_id = @w AND id = @id
            """);
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("id", id);
        await using var reader = await read.ExecuteReaderAsync(ct);
        if (!await reader.ReadAsync(ct))
        {
            return null;
        }

        return new PrivacyRequestView(id, reader.GetString(0), reader.GetString(1), reader.GetString(2), reader.GetFieldValue<DateTimeOffset>(6))
        {
            Report = JsonSerializer.Deserialize<List<PrivacyPart>>(reader.GetString(3), Web) ?? [],
            Export = reader.IsDBNull(4) ? null : JsonElement.Parse(reader.GetString(4)),
            Error = reader.IsDBNull(5) ? null : reader.GetString(5),
            CompletedAt = reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
            RequestedBy = reader.GetString(8),
        };
    }

    /// <summary>The workspace's requests, the newest first, after the request a cursor names; each without what an export holds, which the
    /// request itself answers. One more than the limit is read, so that the caller knows whether a page follows.</summary>
    /// <param name="workspace">The workspace.</param>
    /// <param name="subject">Only this person's requests, when given.</param>
    /// <param name="after">The last request of the page before, when there was one.</param>
    /// <param name="limit">How many to read.</param>
    /// <param name="ct">Cancellation.</param>
    public async ValueTask<IReadOnlyList<PrivacyRequestView>> ListAsync(WorkspaceId workspace, string? subject, Guid? after, int limit, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT id, subject, kind, state, report, error, created_at, completed_at, requested_by FROM prism_studio.privacy_requests
             WHERE workspace_id = @w AND (@subject IS NULL OR subject = @subject)
               AND (@after IS NULL OR (created_at, id) < (SELECT created_at, id FROM prism_studio.privacy_requests WHERE workspace_id = @w AND id = @after))
             ORDER BY created_at DESC, id DESC LIMIT @limit
            """);
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.Add(new Npgsql.NpgsqlParameter("subject", NpgsqlTypes.NpgsqlDbType.Text) { Value = (object?)subject ?? DBNull.Value });
        read.Parameters.Add(new Npgsql.NpgsqlParameter("after", NpgsqlTypes.NpgsqlDbType.Uuid) { Value = (object?)after ?? DBNull.Value });
        read.Parameters.AddWithValue("limit", limit);
        var requests = new List<PrivacyRequestView>();
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            requests.Add(new PrivacyRequestView(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetFieldValue<DateTimeOffset>(6))
            {
                Report = JsonSerializer.Deserialize<List<PrivacyPart>>(reader.GetString(4), Web) ?? [],
                Error = reader.IsDBNull(5) ? null : reader.GetString(5),
                CompletedAt = reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7),
                RequestedBy = reader.GetString(8),
            });
        }

        return requests;
    }

    /// <summary>Records where a request stands.</summary>
    public async ValueTask SetAsync(WorkspaceId workspace, Guid id, string state, IReadOnlyList<PrivacyPart> report, JsonElement? export, string? error, DateTimeOffset? completedAt,
        CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var update = tx.Command("""
            UPDATE prism_studio.privacy_requests SET state = @state, report = @report::jsonb, export = @export::jsonb, error = @error, completed_at = @completed
            WHERE workspace_id = @w AND id = @id
            """);
        update.Parameters.AddWithValue("w", workspace.Value);
        update.Parameters.AddWithValue("id", id);
        update.Parameters.AddWithValue("state", state);
        update.Parameters.AddWithValue("report", JsonSerializer.Serialize(report.Select(p => p with { Exported = null }), Web));
        update.Parameters.AddWithValue("export", export is { } e ? e.GetRawText() : DBNull.Value);
        update.Parameters.AddWithValue("error", (object?)error ?? DBNull.Value);
        update.Parameters.AddWithValue("completed", (object?)completedAt ?? DBNull.Value);
        await update.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }
}

/// <summary>A person's data (T11.6; L06, sections 6 and 7.1): <c>POST /privacy/requests</c> with a subject and <c>export</c> or <c>delete</c>, an
/// operation across Studio's modules and every component, each a part (<see cref="IPrivacyParticipant"/>) that reports what it removed or
/// exported. An administrator asks; the request is recorded as <c>studio.privacy.requested</c>.</summary>
public sealed class PrivacyService(PrivacyStore store, IJobQueue jobs, IWorkspaceContext workspace, TimeProvider time, IStudioAuditor audit)
{
    /// <summary>The kind of an operation.</summary>
    public const string Kind = "privacy";

    /// <summary>Queues a request.</summary>
    public async Task<Result<PrivacyRequestView>> RequestAsync(PrivacyRequestBody? body, CancellationToken ct)
    {
        if (!workspace.Holds(Permission.ManageMembers))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner asks for a person's data.");
        }

        if (body?.Subject is not { Length: > 0 and <= 200 } subject || subject.Any(char.IsWhiteSpace))
        {
            return Invalid("subject", "subject is the person: user:<id>, or a visitor's identifier.");
        }

        if (body.Kind is not ("export" or "delete"))
        {
            return Invalid("kind", "kind is export or delete.");
        }

        var ws = workspace.RequireWorkspace();
        var principal = workspace.RequirePrincipal();
        var request = new PrivacyRequestView(Guid.CreateVersion7(time.GetUtcNow()), subject, body.Kind, OperationStates.Queued, time.GetUtcNow()) { RequestedBy = principal.Subject };
        await store.AddAsync(ws, request, principal.Subject, ct);
        await QueueAsync(ws, request, ct);
        var (kind, actor) = AuditActors.Of(principal);
        await AuditAsync(ws, request, kind, actor, reason: null, ct);
        return request;
    }

    /// <summary>Queues a person's deletion that Studio asks for itself, as the system principal <c>system:privacy</c> with a reason that the audit
    /// record names (T11.6): the same request and the same parts as an administrator's request of kind <c>delete</c>. The request's identifier is
    /// the caller's, so that a reason delivered twice records one request; a request already recorded, still queued and with no job waiting for it
    /// (the job was not queued when the request was recorded) is queued again. Null when the request was recorded before.</summary>
    /// <param name="ws">The workspace.</param>
    /// <param name="id">The request's identifier.</param>
    /// <param name="subject">The person: <c>user:&lt;id&gt;</c>.</param>
    /// <param name="reason">Why, such as <c>identity.user_deleted</c>.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<PrivacyRequestView?> DeleteForAsync(WorkspaceId ws, Guid id, string subject, string reason, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(subject);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        var request = new PrivacyRequestView(id, subject, "delete", OperationStates.Queued, time.GetUtcNow()) { RequestedBy = SystemActor };
        if (!await store.AddOnceAsync(ws, request, SystemActor, ct))
        {
            if (await store.FindAsync(ws, id, ct) is { State: OperationStates.Queued } queued && !await store.HasPendingJobAsync(ws, id, ct))
            {
                await QueueAsync(ws, queued, ct);
            }

            return null;
        }

        await QueueAsync(ws, request, ct);
        await AuditAsync(ws, request, AuditActors.System, SystemActor, reason, ct);
        return request;
    }

    /// <summary>The system principal of the requests Studio asks for itself, and of the worker that runs every request.</summary>
    public const string SystemActor = "system:privacy";

    private async ValueTask QueueAsync(WorkspaceId ws, PrivacyRequestView request, CancellationToken ct)
    {
        // The job is the workspace's, which the worker opens the scope of.
        using var scope = WorkspaceScope.Begin(ws);
        await jobs.EnqueueAsync(new JobRequest(PrivacyWorker.Queue, PrivacyWorker.JobKind, JsonSerializer.SerializeToElement(new { request = request.Id }))
        {
            FairKey = ws.Value,
        }, ct);
    }

    private ValueTask AuditAsync(WorkspaceId ws, PrivacyRequestView request, string kind, string actor, string? reason, CancellationToken ct)
    {
        var details = new Dictionary<string, string> { ["kind"] = request.Kind, ["request"] = request.Id.ToString("D") };
        if (reason is not null)
        {
            details["reason"] = reason;
        }

        return audit.RecordAsync(ws, new AuditEntry(kind, actor, "studio.privacy.requested", "subject", request.Subject, "success", time.GetUtcNow())
        {
            Details = details,
            TraceId = Activity.Current?.TraceId.ToString(),
        }, ct);
    }

    /// <summary>A request of the workspace.</summary>
    public async Task<Result<PrivacyRequestView>> GetAsync(Guid id, CancellationToken ct)
    {
        if (!workspace.Holds(Permission.ManageMembers))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner reads a person's requests.");
        }

        return await store.FindAsync(workspace.RequireWorkspace(), id, ct) is { } found
            ? found
            : StudioErrors.Create(StudioErrors.NotFound, "There is no such request.");
    }

    /// <summary>The workspace's requests, the newest first, a page at a time: each with its kind, its subject, its state, who asked and when, and
    /// what each part did; what an export holds is read with the request itself. For whoever may ask one.</summary>
    /// <param name="subject">Only this person's requests, when given.</param>
    /// <param name="cursor">The cursor of the page before: its <c>nextCursor</c>.</param>
    /// <param name="limit">The size of a page.</param>
    /// <param name="ct">Cancellation.</param>
    public async Task<Result<Kernel.Paging.Page<PrivacyRequestView>>> ListAsync(string? subject, string? cursor, int limit, CancellationToken ct)
    {
        if (!workspace.Holds(Permission.ManageMembers))
        {
            return StudioErrors.Create(StudioErrors.AuthForbidden, "Only an administrator or the owner reads people's requests.");
        }

        Guid? after = null;
        if (!string.IsNullOrEmpty(cursor))
        {
            if (!Guid.TryParse(cursor, out var last))
            {
                return Invalid("cursor", "The cursor is not one a page of requests gave: start again from the first page.");
            }

            after = last;
        }

        if (subject is { Length: > 200 })
        {
            return Invalid("subject", "subject is the person: user:<id>, or a visitor's identifier.");
        }

        var rows = await store.ListAsync(workspace.RequireWorkspace(), string.IsNullOrEmpty(subject) ? null : subject, after, limit + 1, ct);
        var page = rows.Take(limit).ToList();
        return new Kernel.Paging.Page<PrivacyRequestView>(page, rows.Count > limit ? page[^1].Id.ToString("D") : null);
    }

    private static Error Invalid(string field, string message) =>
        new("studio.validation", message, ErrorKind.Validation) { Fields = [new FieldError(field, "invalid", message)] };
}

/// <summary>A person's request as an operation (<c>GET /operations/{id}</c>).</summary>
public sealed class PrivacyOperations(PrivacyStore store, IWorkspaceContext context) : IOperationSource
{
    /// <inheritdoc />
    public async ValueTask<OperationView?> FindAsync(WorkspaceId workspace, Guid id, CancellationToken ct)
    {
        if (!context.Holds(Permission.ManageMembers) || await store.FindAsync(workspace, id, ct) is not { } request)
        {
            return null;
        }

        return new OperationView(request.Id, PrivacyService.Kind, request.State, request.CreatedAt)
        {
            Progress = request.State switch { OperationStates.Succeeded => 1, OperationStates.Running => 0.5, _ => 0 },
            Result = request.State == OperationStates.Succeeded ? new { request = request.Id, report = request.Report } : null,
            Error = request.Error is { } error ? new OperationError("studio.privacy.incomplete", error) : null,
            CompletedAt = request.CompletedAt,
        };
    }
}

/// <summary>Runs the requests (T11.6): every part for the subject, as the workspace's system principal. A part that fails fails the request with
/// what the others did, and the job is taken up again, five times in all; each part's deletion finds nothing the second time, so an interrupted
/// request resumes.</summary>
public sealed partial class PrivacyWorker(IJobQueue jobs, PrivacyStore store, IEnumerable<IPrivacyParticipant> participants, TimeProvider time,
    ILogger<PrivacyWorker> logger, DeletedAccountCompletion? completion = null) : BackgroundService
{
    /// <summary>The queue.</summary>
    public const string Queue = "privacy";

    /// <summary>The kind of its jobs.</summary>
    public const string JobKind = "privacy.request";

    private readonly string _worker = $"{Environment.MachineName}/{Guid.NewGuid():N}";

    /// <summary>Leases and runs one batch; how many jobs it took.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var leased = await jobs.LeaseAsync(Queue, _worker, 2, TimeSpan.FromMinutes(10), ct);
        foreach (var job in leased)
        {
            if (job.Workspace is not { } ws || await store.FindAsync(new WorkspaceId(ws), job.Payload.GetProperty("request").GetGuid(), ct) is not { } request)
            {
                await jobs.CompleteAsync(job.Id, _worker, CancellationToken.None);
                continue;
            }

            var workspace = new WorkspaceId(ws);
            using var scope = WorkspaceScope.Begin(workspace);
            var ok = await RunAsync(workspace, request, ct);
            if (ok || job.Attempts >= 5)
            {
                await jobs.CompleteAsync(job.Id, _worker, CancellationToken.None);
            }
            else
            {
                await jobs.FailAsync(job.Id, _worker, time.GetUtcNow().AddMinutes(1), CancellationToken.None);
            }
        }

        return leased.Count;
    }

    /// <summary>Runs every part for a request; true when every part did its share.</summary>
    public async Task<bool> RunAsync(WorkspaceId workspace, PrivacyRequestView request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        await store.SetAsync(workspace, request.Id, OperationStates.Running, request.Report, request.Export, null, null, ct);
        // What the parts need in the components: Prism-Agents' deletion and the reading of a person's runs with their content, Prism AI
        // Workflow's erasure, and in Prism-RAG the reading of every memory for an export and the forgetting of a person, which is a tenant
        // administrator's.
        var by = new Principal(workspace, PrivacyService.SystemActor, PrincipalKind.System)
            .WithPermissions(["data.delete", "runs.read", "runs.read_content", "prism.workflow.erase", "rag.knowledge.read", "rag.admin.manage"]);
        var report = new List<PrivacyPart>();
        foreach (var participant in participants)
        {
            try
            {
                report.Add(request.Kind == "delete" ? await participant.DeleteAsync(by, request.Subject, ct) : await participant.ExportAsync(by, request.Subject, ct));
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogPartFailed(logger, participant.Name, exception.GetType().Name);
                report.Add(new PrivacyPart(participant.Name, 0) { Error = exception is PlaneException plane ? plane.Error.Message : exception.GetType().Name });
            }
        }

        var failed = report.Where(p => p.Error is not null).ToList();
        JsonElement? export = request.Kind == "export"
            ? JsonSerializer.SerializeToElement(report.Where(p => p.Exported is not null).ToDictionary(p => p.Part, p => p.Exported!.Value))
            : null;
        await store.SetAsync(workspace, request.Id, failed.Count == 0 ? OperationStates.Succeeded : OperationStates.Failed, report, export,
            failed.Count == 0 ? null : "Not every part did its share: " + string.Join(", ", failed.Select(p => p.Part)), time.GetUtcNow(), ct);

        // The erasure a deleted account started: when it is done in every workspace, the account's row gives up the person's address and name.
        // A failure here leaves the request done and the job to be taken up again, where the parts find nothing left to delete.
        if (failed.Count == 0 && completion is not null && request is { Kind: "delete", RequestedBy: PrivacyService.SystemActor })
        {
            try
            {
                await completion.CompleteAsync(request.Subject, ct);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogPartFailed(logger, "account", exception.GetType().Name);
                return false;
            }
        }

        return failed.Count == 0;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            int taken;
            try
            {
                taken = await RunOnceAsync(stoppingToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception.GetType().Name);
                taken = 0;
            }

            if (taken == 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), time, stoppingToken);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A person's request failed in its part {Part} ({Error}).")]
    private static partial void LogPartFailed(ILogger logger, string part, string error);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The requests of people failed ({Error}).")]
    private static partial void LogFailed(ILogger logger, string error);
}

/// <summary>A person's account deleted (<c>identity.user_deleted</c>, which a SCIM deletion publishes): the same erasure as an administrator's request
/// of kind <c>delete</c>, in every workspace the person is a member of, directly or through a directory group, asked by <c>system:privacy</c> with
/// the reason <c>identity.user_deleted</c> (T11.6). Each workspace's request takes its identifier from the event's and the workspace's, so that an
/// event delivered again records no second request.</summary>
public sealed class UserDeletedPrivacyHandler(StudioDataSource source, PrivacyService privacy, DeletedAccountCompletion? completion = null)
    : Infrastructure.Messaging.IIntegrationEventHandler
{
    /// <summary>The type of the event, and the reason of the requests.</summary>
    public static string EventType => Identity.Contracts.UserDeleted.EventType;

    /// <inheritdoc />
    public IReadOnlyCollection<string> Types => [EventType];

    /// <inheritdoc />
    public async ValueTask HandleAsync(Infrastructure.Messaging.OutboxMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Payload.ValueKind != JsonValueKind.Object || !message.Payload.TryGetProperty("userId", out var value)
            || value.ValueKind != JsonValueKind.String || !value.TryGetGuid(out var user))
        {
            return;
        }

        var workspaces = await WorkspacesOfAsync(user, ct);
        foreach (var workspace in workspaces)
        {
            await privacy.DeleteForAsync(workspace, RequestId(message.Id, workspace), $"user:{user:D}", EventType, ct);
        }

        // A person in no workspace has nothing to erase there: the account's row is erased at once. Otherwise the worker erases it when the
        // last workspace's request is done.
        if (workspaces.Count == 0 && completion is not null)
        {
            await completion.CompleteAsync($"user:{user:D}", ct);
        }
    }

    /// <summary>The identifier of the request an event asks of a workspace: the same for the same event and workspace.</summary>
    public static Guid RequestId(Guid message, WorkspaceId workspace)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes($"{message:N}\n{workspace.Value}"));
        return new Guid(hash.AsSpan(0, 16));
    }

    // The person's workspaces, whatever their state, by the function that reads memberships across workspaces.
    private async Task<IReadOnlyList<WorkspaceId>> WorkspacesOfAsync(Guid user, CancellationToken ct)
    {
        var found = new List<WorkspaceId>();
        await using var tx = await source.BeginAsync(ct);
        await using var read = tx.Command("SELECT DISTINCT workspace_id FROM prism_studio.memberships_of(@u) ORDER BY workspace_id");
        read.Parameters.AddWithValue("u", user);
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            found.Add(new WorkspaceId(reader.GetString(0)));
        }

        return found;
    }
}

/// <summary>The end of a deleted account's erasure (T11.6; FR-ID-042): when every request that <c>system:privacy</c> asked for the person has
/// succeeded, in whichever workspaces they were in, the Identity module erases the account's row (<see cref="Identity.Contracts.IDeletedAccounts"/>):
/// the address is free to register again, and the identifier stays for the audit trail. A request still waiting, running or failed keeps the row
/// as it is, so that an operator sees whose erasure is not done.</summary>
public sealed class DeletedAccountCompletion(StudioDataSource source, SystemScope system, Identity.Contracts.IDeletedAccounts? accounts = null)
{
    /// <summary>Erases the account's row when no request of the system for the subject is still to be done; true when it erased it.</summary>
    public async ValueTask<bool> CompleteAsync(string subject, CancellationToken ct)
    {
        // A host without accounts of its own (the host supplies identity) has no row to erase.
        if (accounts is null || MembershipPrivacy.PersonOf(subject) is not { } user)
        {
            return false;
        }

        // The person's requests in every workspace, which only the system scope reads together.
        using (system.Begin("privacy"))
        {
            await using var tx = await source.BeginAsync(ct);
            await using var read = tx.Command("""
                SELECT EXISTS (SELECT 1 FROM prism_studio.privacy_requests WHERE subject = @s AND kind = 'delete' AND requested_by = @by AND state <> 'succeeded')
                """);
            read.Parameters.AddWithValue("s", subject);
            read.Parameters.AddWithValue("by", PrivacyService.SystemActor);
            if ((bool)(await read.ExecuteScalarAsync(ct))!)
            {
                return false;
            }
        }

        return await accounts.EraseAsync(user, ct);
    }
}

/// <summary>The Workspaces module's part: the subject's membership of the workspace and the grants made to them.</summary>
public sealed class MembershipPrivacy(StudioDataSource source) : IPrivacyParticipant
{
    /// <inheritdoc />
    public string Name => "workspaces";

    /// <inheritdoc />
    public async ValueTask<PrivacyPart> ExportAsync(Principal by, string subject, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (PersonOf(subject) is not { } person)
        {
            return new PrivacyPart(Name, 0);
        }

        await using var tx = await source.BeginForAsync(by.Workspace, ct);
        var rows = new List<object>();
        await using (var members = tx.Command("SELECT role, joined_at FROM prism_studio.workspace_members WHERE workspace_id = @w AND user_id = @u"))
        {
            members.Parameters.AddWithValue("w", by.Workspace.Value);
            members.Parameters.AddWithValue("u", person);
            await using var reader = await members.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                rows.Add(new { membership = reader.GetString(0), joinedAt = reader.GetFieldValue<DateTimeOffset>(1) });
            }
        }

        await using (var grants = tx.Command("SELECT resource_kind, resource_id, role FROM prism_studio.resource_grants WHERE workspace_id = @w AND principal_kind = 'user' AND principal_id = @u"))
        {
            grants.Parameters.AddWithValue("w", by.Workspace.Value);
            grants.Parameters.AddWithValue("u", person);
            await using var reader = await grants.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                rows.Add(new { grant = reader.GetString(0), resource = reader.GetString(1), role = reader.GetString(2) });
            }
        }

        return new PrivacyPart(Name, rows.Count) { Exported = JsonSerializer.SerializeToElement(rows) };
    }

    /// <inheritdoc />
    public async ValueTask<PrivacyPart> DeleteAsync(Principal by, string subject, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (PersonOf(subject) is not { } person)
        {
            return new PrivacyPart(Name, 0);
        }

        await using var tx = await source.BeginForAsync(by.Workspace, ct);
        var removed = 0;
        foreach (var sql in (string[])[
            "DELETE FROM prism_studio.resource_grants WHERE workspace_id = @w AND principal_kind = 'user' AND principal_id = @u",
            "DELETE FROM prism_studio.workspace_members WHERE workspace_id = @w AND user_id = @u AND role <> 'owner'"])
        {
            await using var delete = tx.Command(sql);
            delete.Parameters.AddWithValue("w", by.Workspace.Value);
            delete.Parameters.AddWithValue("u", person);
            removed += await delete.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        return new PrivacyPart(Name, removed);
    }

    /// <summary>The person a subject names, when it names one by their identifier.</summary>
    public static Guid? PersonOf(string subject)
    {
        ArgumentNullException.ThrowIfNull(subject);
        return Guid.TryParse(subject.StartsWith("user:", StringComparison.Ordinal) ? subject[5..] : subject, out var person) ? person : null;
    }
}

/// <summary>Prism-Agents' part: its runs, sessions, memory and records of the subject, deleted by the component as an operation of its own. An
/// export holds what the agent plane reads of the person: the record Prism-Agents keeps of each run they started (its agent, its state, its tool
/// calls with their arguments and results, the passages that reached the model, its tokens and cost), by the runs Studio links to them
/// (<see cref="ISubjectRuns"/>). The plane reads no session and no memory of Prism-Agents by person, which the export says.</summary>
public sealed class AgentsPrivacy(IAgentPlane agents, ISubjectRuns? runs = null) : IPrivacyParticipant
{
    /// <summary>The most runs an export reads from Prism-Agents, the newest first.</summary>
    public const int MaxRuns = 500;

    private const string NoSessions =
        "Prism-Agents' own sessions and memory of the person are not included: the agent plane reads none of them by person. "
        + "The transcripts Studio keeps of their conversations are in the part 'apps'.";

    /// <inheritdoc />
    public string Name => "prism-agents";

    /// <inheritdoc />
    public async ValueTask<PrivacyPart> ExportAsync(Principal by, string subject, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (!agents.IsAvailable)
        {
            return new PrivacyPart(Name, 0);
        }

        var notIncluded = new List<string> { NoSessions };
        var exported = new List<object>();
        if (runs is null)
        {
            notIncluded.Add("The records of the person's runs are not included: this host links no runs to people.");
        }
        else
        {
            var started = await runs.ListAsync(by.Workspace, subject, MaxRuns + 1, ct);
            if (started.Count > MaxRuns)
            {
                notIncluded.Add($"Only the {MaxRuns} newest runs the person started are included.");
            }

            foreach (var run in started.Take(MaxRuns).Where(r => r.Component == "agents"))
            {
                // A run Prism-Agents keeps no longer (its retention, or a deletion) has no record to export.
                if (await agents.GetRunRecordAsync(by, new RunId(run.Run), ct) is not { } record)
                {
                    continue;
                }

                exported.Add(new
                {
                    run = run.Run,
                    startedAt = record.StartedAt ?? run.StartedAt,
                    finishedAt = record.FinishedAt,
                    agent = record.Agent,
                    agentVersion = record.AgentVersion,
                    status = record.Status,
                    error = record.Error,
                    inputTokens = record.InputTokens,
                    outputTokens = record.OutputTokens,
                    cost = record.Cost,
                    currency = record.Currency,
                    toolCalls = record.ToolCalls.Select(call => new { step = call.Step, tool = call.Tool, state = call.State, arguments = call.Arguments, result = call.Result, at = call.StartedAt }),
                    sources = record.Sources.Select(source => new { number = source.Number, document = source.Document, name = source.DocumentName, dataset = source.Dataset, pages = source.Pages }),
                });
            }
        }

        return new PrivacyPart(Name, exported.Count) { Exported = JsonSerializer.SerializeToElement(new { runs = exported, notIncluded }, Web) };
    }

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web) { DefaultIgnoreCondition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull };

    /// <inheritdoc />
    public async ValueTask<PrivacyPart> DeleteAsync(Principal by, string subject, CancellationToken ct)
    {
        if (!agents.IsAvailable)
        {
            return new PrivacyPart(Name, 0);
        }

        var operation = await agents.DeleteUserDataAsync(by, subject, ct);
        return operation.State is "Failed" or "Withdrawn"
            ? new PrivacyPart(Name, 0) { Error = $"Prism-Agents' deletion {operation.Id} is {operation.State}." }
            : new PrivacyPart(Name, 1);
    }
}

/// <summary>Prism-RAG's part (T10.1; L06, section 7.1): the person is forgotten in each context binding of the workspace, their messages and memory
/// items removed by Prism-RAG. An export holds what Prism-RAG remembers of the person in each binding: the items and the messages of every memory
/// that name them as their end user, read through the plane's forwarding of Prism-RAG's own routes (the memories, then each memory's items and
/// messages a page at a time, kept where the end user is the subject, since Prism-RAG has no list by person). The documents the person uploaded
/// are not read, which the export says. Without the context plane, or without a binding, there is nothing to remove or export.</summary>
public sealed class ContextPrivacy(IContextPlane context, IContextBindingSource bindings) : IPrivacyParticipant
{
    /// <summary>The most pages of a memory's items, and of its messages, an export reads; a page holds 200.</summary>
    public const int MaxPages = 50;

    private const int PageSize = 200;

    private const string NoDocuments =
        "The documents the person uploaded are not included: Prism-RAG lists a dataset's documents without saying them by who uploaded them, and has no export of a person's data.";

    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    /// <inheritdoc />
    public string Name => "prism-rag";

    /// <inheritdoc />
    public async ValueTask<PrivacyPart> ExportAsync(Principal by, string subject, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (!context.IsAvailable)
        {
            return new PrivacyPart(Name, 0);
        }

        var count = 0;
        var exported = new List<object>();
        var notIncluded = new List<string> { NoDocuments };
        var errors = new List<string>();
        foreach (var binding in await bindings.ListAsync(by.Workspace, ct))
        {
            try
            {
                // A binding whose Prism-RAG has no memories for the workspace answers an empty list, or that it has no such tenant.
                if (await ReadAsync(by, binding.Slug, "rag/v1/memories", null, ct) is not { ValueKind: JsonValueKind.Array } memories)
                {
                    continue;
                }

                var held = new List<object>();
                foreach (var memory in memories.EnumerateArray())
                {
                    if (Text(memory, "id") is not { } id)
                    {
                        continue;
                    }

                    var (items, moreItems) = await OfSubjectAsync(by, binding.Slug, $"rag/v1/memories/{Uri.EscapeDataString(id)}/items", subject, ct);
                    var (messages, moreMessages) = await OfSubjectAsync(by, binding.Slug, $"rag/v1/memories/{Uri.EscapeDataString(id)}/messages", subject, ct);
                    if (moreItems || moreMessages)
                    {
                        notIncluded.Add($"The memory '{Text(memory, "name") ?? id}' of the binding '{binding.Slug}' holds more than {MaxPages * PageSize} "
                            + $"{(moreItems ? "items" : "messages")}: only the first {MaxPages * PageSize} were read for the person's.");
                    }

                    if (items.Count + messages.Count > 0)
                    {
                        count += items.Count + messages.Count;
                        held.Add(new { memory = id, name = Text(memory, "name"), items, messages });
                    }
                }

                if (held.Count > 0)
                {
                    exported.Add(new { binding = binding.Slug, memories = held });
                }
            }
            catch (PlaneException exception)
            {
                errors.Add($"{binding.Slug}: {exception.Error.Message}");
            }
        }

        return new PrivacyPart(Name, count)
        {
            Exported = JsonSerializer.SerializeToElement(new { bindings = exported, notIncluded }, Web),
            Error = errors.Count == 0 ? null : $"Prism-RAG's memories of the person were not read in {string.Join(", ", errors)}.",
        };
    }

    /// <inheritdoc />
    public async ValueTask<PrivacyPart> DeleteAsync(Principal by, string subject, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(by);
        if (!context.IsAvailable)
        {
            return new PrivacyPart(Name, 0);
        }

        long removed = 0;
        var errors = new List<string>();
        foreach (var binding in await bindings.ListAsync(by.Workspace, ct))
        {
            try
            {
                var report = await context.ForgetUserAsync(by, binding.Slug, subject, ct);
                removed += report.Removed.Values.Sum();
            }
            catch (PlaneException exception)
            {
                errors.Add($"{binding.Slug}: {exception.Error.Code}");
            }
        }

        return new PrivacyPart(Name, (int)Math.Min(removed, int.MaxValue)) { Error = errors.Count == 0 ? null : $"Prism-RAG did not forget the person in {string.Join(", ", errors)}." };
    }

    // The entries of a paged list of Prism-RAG whose end user is the subject, and whether the list went on past what was read.
    private async Task<(List<JsonElement> Found, bool More)> OfSubjectAsync(Principal by, string binding, string path, string subject, CancellationToken ct)
    {
        var found = new List<JsonElement>();
        string? cursor = null;
        for (var page = 0; page < MaxPages; page++)
        {
            var query = $"limit={PageSize}" + (cursor is null ? string.Empty : $"&cursor={Uri.EscapeDataString(cursor)}");
            if (await ReadAsync(by, binding, path, query, ct) is not { ValueKind: JsonValueKind.Object } answer
                || !answer.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            {
                return (found, false);
            }

            found.AddRange(items.EnumerateArray().Where(item => Text(item, "endUser") == subject).Select(item => item.Clone()));
            cursor = Text(answer, "nextCursor");
            if (cursor is null)
            {
                return (found, false);
            }
        }

        return (found, true);
    }

    // What Prism-RAG answers a read with, through the forwarding of its own routes; null when it has no such resource, and a failure of the plane
    // for any other refusal, so that the part reports the binding.
    private async Task<JsonElement?> ReadAsync(Principal by, string binding, string path, string? query, CancellationToken ct)
    {
        var response = await context.ForwardAsync(by, binding, new ForwardedRequest("GET", path)
        {
            Query = query,
            Headers = [new KeyValuePair<string, string>("Accept", "application/json")],
        }, ct);
        await using var body = response.Body;
        if (response.Status == 404)
        {
            return null;
        }

        if (response.Status is < 200 or >= 300 || body is null)
        {
            throw new PlaneException(StudioErrors.Create(StudioErrors.ContextUnavailable, $"Prism-RAG answered {response.Status} to a read of '{path}'."));
        }

        using var document = await JsonDocument.ParseAsync(body, cancellationToken: ct);
        return document.RootElement.Clone();
    }

    private static string? Text(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
