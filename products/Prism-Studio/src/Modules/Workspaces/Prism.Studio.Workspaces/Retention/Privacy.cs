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
            SELECT subject, kind, state, report, export, error, created_at, completed_at FROM prism_studio.privacy_requests WHERE workspace_id = @w AND id = @id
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
        };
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
        var request = new PrivacyRequestView(Guid.CreateVersion7(time.GetUtcNow()), subject, body.Kind, OperationStates.Queued, time.GetUtcNow());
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
        var request = new PrivacyRequestView(id, subject, "delete", OperationStates.Queued, time.GetUtcNow());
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
    ILogger<PrivacyWorker> logger) : BackgroundService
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
        var by = new Principal(workspace, PrivacyService.SystemActor, PrincipalKind.System).WithPermissions(["data.delete", "runs.read", "runs.read_content", "prism.workflow.erase"]);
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
public sealed class UserDeletedPrivacyHandler(StudioDataSource source, PrivacyService privacy) : Infrastructure.Messaging.IIntegrationEventHandler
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

        foreach (var workspace in await WorkspacesOfAsync(user, ct))
        {
            await privacy.DeleteForAsync(workspace, RequestId(message.Id, workspace), $"user:{user:D}", EventType, ct);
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

/// <summary>Prism-Agents' part: its runs, sessions, memory and records of the subject, deleted by the component as an operation of its own.</summary>
public sealed class AgentsPrivacy(IAgentPlane agents) : IPrivacyParticipant
{
    /// <inheritdoc />
    public string Name => "prism-agents";

    /// <inheritdoc />
    public ValueTask<PrivacyPart> ExportAsync(Principal by, string subject, CancellationToken ct) =>

        // Prism-Agents exports a person's data with the tenant's export; a request names what it holds of them by run in Studio's own parts.
        ValueTask.FromResult(new PrivacyPart(Name, 0));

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
/// items removed by Prism-RAG. Without the context plane, or without a binding, there is nothing to remove.</summary>
public sealed class ContextPrivacy(IContextPlane context, IContextBindingSource bindings) : IPrivacyParticipant
{
    /// <inheritdoc />
    public string Name => "prism-rag";

    /// <inheritdoc />
    public ValueTask<PrivacyPart> ExportAsync(Principal by, string subject, CancellationToken ct) =>

        // Prism-RAG's memories of a person are read in the Context area; a request names what Studio's own parts hold.
        ValueTask.FromResult(new PrivacyPart(Name, 0));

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
}
