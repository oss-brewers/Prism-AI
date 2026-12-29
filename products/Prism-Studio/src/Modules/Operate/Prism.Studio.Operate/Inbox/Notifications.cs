using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Studio.Apps;
using Prism.Studio.Identity.Contracts;
using Prism.Studio.Infrastructure.Api;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Kernel;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Operate.Inbox;

/// <summary>A notification of the inbox: an item that waited, or waits, for the person.</summary>
public sealed record NotificationView(Guid Id, string Item, string RunId, string Kind, string Title, DateTimeOffset CreatedAt)
{
    /// <summary>When the person saw it.</summary>
    public DateTimeOffset? ReadAt { get; init; }

    /// <summary>Whether the item no longer waits.</summary>
    public bool Done { get; init; }
}

/// <summary>The person's notifications, newest first, with how many are unread among those whose items still wait.</summary>
public sealed record NotificationPage(IReadOnlyList<NotificationView> Items, int Unread);

/// <summary>Whether the person is told by email.</summary>
public sealed record NotificationSettingsView(bool Email);

/// <summary>The body of <c>POST /notifications:read</c>: the notifications seen, or all of them.</summary>
public sealed record NotificationsReadBody
{
    /// <summary>The notifications; none for all.</summary>
    public IReadOnlyList<Guid>? Ids { get; init; }
}

/// <summary>The body of <c>PUT /notifications/settings</c>.</summary>
public sealed record NotificationSettingsBody
{
    /// <summary>Whether to be told by email.</summary>
    public bool? Email { get; init; }
}

/// <summary>The inbox's notifications and the people's choices of email (T11.2).</summary>
public interface INotificationStore
{
    /// <summary>Writes a row for each person, once for an item; the people newly told.</summary>
    ValueTask<IReadOnlyList<Guid>> AddAsync(WorkspaceId workspace, InboxArrival item, string title, IReadOnlyCollection<Guid> people, DateTimeOffset at, CancellationToken ct);

    /// <summary>Marks an item's rows done, or every row of a run.</summary>
    ValueTask DoneAsync(WorkspaceId workspace, RunId run, string? item, DateTimeOffset at, CancellationToken ct);

    /// <summary>A person's notifications, newest first.</summary>
    ValueTask<NotificationPage> ListAsync(WorkspaceId workspace, Guid person, int limit, CancellationToken ct);

    /// <summary>Marks a person's notifications read: those given, or all.</summary>
    ValueTask MarkReadAsync(WorkspaceId workspace, Guid person, IReadOnlyList<Guid>? ids, DateTimeOffset at, CancellationToken ct);

    /// <summary>Whether a person is told by email; yes until they turn it off.</summary>
    ValueTask<bool> EmailAllowedAsync(WorkspaceId workspace, Guid person, CancellationToken ct);

    /// <summary>Sets whether a person is told by email.</summary>
    ValueTask SetEmailAsync(WorkspaceId workspace, Guid person, bool email, DateTimeOffset at, CancellationToken ct);

    /// <summary>Whether a notification of an item is still to be sent to a person by email: the row exists and the item waits.</summary>
    ValueTask<bool> StillWaitingAsync(WorkspaceId workspace, Guid person, string item, CancellationToken ct);

    /// <summary>The workspace's name, for an email.</summary>
    ValueTask<string> WorkspaceNameAsync(WorkspaceId workspace, CancellationToken ct);
}

/// <summary>The people an item is for (T11.2): the members it names directly, the members of the groups and roles it names, and every member
/// whose role gives the permission when it names no one or names the deciders' group.</summary>
public interface IInboxRecipients
{
    /// <summary>The members an item's assignees name.</summary>
    ValueTask<IReadOnlyList<Guid>> ResolveAsync(WorkspaceId workspace, IReadOnlyList<string> assignees, string permission, CancellationToken ct);
}

/// <summary>The notifications on Studio's schema, under the workspace's row-level security.</summary>
public sealed class PostgreSqlNotificationStore(StudioDataSource source) : INotificationStore
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Guid>> AddAsync(WorkspaceId workspace, InboxArrival item, string title, IReadOnlyCollection<Guid> people, DateTimeOffset at,
        CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        ArgumentNullException.ThrowIfNull(people);
        var told = new List<Guid>();
        if (people.Count == 0)
        {
            return told;
        }

        await using var tx = await source.BeginForAsync(workspace, ct);
        foreach (var person in people.Distinct())
        {
            await using var insert = tx.Command("""
                INSERT INTO prism_studio.notifications (id, workspace_id, user_id, item_id, run_id, kind, title, created_at)
                VALUES (@id, @w, @u, @item, @run, @kind, @title, @at) ON CONFLICT (workspace_id, user_id, item_id) DO NOTHING
                """);
            insert.Parameters.AddWithValue("id", Guid.CreateVersion7(at));
            insert.Parameters.AddWithValue("w", workspace.Value);
            insert.Parameters.AddWithValue("u", person);
            insert.Parameters.AddWithValue("item", item.Id);
            insert.Parameters.AddWithValue("run", item.Run.Value);
            insert.Parameters.AddWithValue("kind", item.Kind);
            insert.Parameters.AddWithValue("title", title);
            insert.Parameters.AddWithValue("at", at);
            if (await insert.ExecuteNonQueryAsync(ct) == 1)
            {
                told.Add(person);
            }
        }

        await tx.CommitAsync(ct);
        return told;
    }

    /// <inheritdoc />
    public async ValueTask DoneAsync(WorkspaceId workspace, RunId run, string? item, DateTimeOffset at, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var update = tx.Command(item is null
            ? "UPDATE prism_studio.notifications SET done_at = @at WHERE workspace_id = @w AND run_id = @run AND done_at IS NULL"
            : "UPDATE prism_studio.notifications SET done_at = @at WHERE workspace_id = @w AND item_id = @item AND done_at IS NULL");
        update.Parameters.AddWithValue("w", workspace.Value);
        update.Parameters.AddWithValue("run", run.Value);
        update.Parameters.AddWithValue("item", (object?)item ?? DBNull.Value);
        update.Parameters.AddWithValue("at", at);
        await update.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask<NotificationPage> ListAsync(WorkspaceId workspace, Guid person, int limit, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        var items = new List<NotificationView>();
        await using (var read = tx.Command("""
            SELECT id, item_id, run_id, kind, title, created_at, read_at, done_at FROM prism_studio.notifications
            WHERE workspace_id = @w AND user_id = @u ORDER BY created_at DESC, id DESC LIMIT @limit
            """))
        {
            read.Parameters.AddWithValue("w", workspace.Value);
            read.Parameters.AddWithValue("u", person);
            read.Parameters.AddWithValue("limit", Math.Clamp(limit, 1, 200));
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                items.Add(new NotificationView(reader.GetGuid(0), reader.GetString(1), reader.GetString(2), reader.GetString(3), reader.GetString(4),
                    reader.GetFieldValue<DateTimeOffset>(5))
                {
                    ReadAt = reader.IsDBNull(6) ? null : reader.GetFieldValue<DateTimeOffset>(6),
                    Done = !reader.IsDBNull(7),
                });
            }
        }

        await using var count = tx.Command("SELECT count(*) FROM prism_studio.notifications WHERE workspace_id = @w AND user_id = @u AND read_at IS NULL AND done_at IS NULL");
        count.Parameters.AddWithValue("w", workspace.Value);
        count.Parameters.AddWithValue("u", person);
        var unread = Convert.ToInt32(await count.ExecuteScalarAsync(ct), System.Globalization.CultureInfo.InvariantCulture);
        return new NotificationPage(items, unread);
    }

    /// <inheritdoc />
    public async ValueTask MarkReadAsync(WorkspaceId workspace, Guid person, IReadOnlyList<Guid>? ids, DateTimeOffset at, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var update = tx.Command(ids is null
            ? "UPDATE prism_studio.notifications SET read_at = @at WHERE workspace_id = @w AND user_id = @u AND read_at IS NULL"
            : "UPDATE prism_studio.notifications SET read_at = @at WHERE workspace_id = @w AND user_id = @u AND read_at IS NULL AND id = ANY(@ids)");
        update.Parameters.AddWithValue("w", workspace.Value);
        update.Parameters.AddWithValue("u", person);
        update.Parameters.AddWithValue("at", at);
        update.Parameters.AddWithValue("ids", (ids ?? []).ToArray());
        await update.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask<bool> EmailAllowedAsync(WorkspaceId workspace, Guid person, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT email FROM prism_studio.notification_settings WHERE workspace_id = @w AND user_id = @u");
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("u", person);
        return await read.ExecuteScalarAsync(ct) is not false;
    }

    /// <inheritdoc />
    public async ValueTask SetEmailAsync(WorkspaceId workspace, Guid person, bool email, DateTimeOffset at, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var upsert = tx.Command("""
            INSERT INTO prism_studio.notification_settings (workspace_id, user_id, email, updated_at) VALUES (@w, @u, @email, @at)
            ON CONFLICT (workspace_id, user_id) DO UPDATE SET email = excluded.email, updated_at = excluded.updated_at
            """);
        upsert.Parameters.AddWithValue("w", workspace.Value);
        upsert.Parameters.AddWithValue("u", person);
        upsert.Parameters.AddWithValue("email", email);
        upsert.Parameters.AddWithValue("at", at);
        await upsert.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <inheritdoc />
    public async ValueTask<bool> StillWaitingAsync(WorkspaceId workspace, Guid person, string item, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT 1 FROM prism_studio.notifications WHERE workspace_id = @w AND user_id = @u AND item_id = @item AND done_at IS NULL");
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("u", person);
        read.Parameters.AddWithValue("item", item);
        return await read.ExecuteScalarAsync(ct) is not null;
    }

    /// <inheritdoc />
    public async ValueTask<string> WorkspaceNameAsync(WorkspaceId workspace, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("SELECT name FROM prism_studio.workspaces WHERE id = @w");
        read.Parameters.AddWithValue("w", workspace.Value);
        return await read.ExecuteScalarAsync(ct) as string ?? workspace.Value;
    }
}

/// <summary>The people an item is for, from the workspace's members, groups and roles.</summary>
public sealed class PostgreSqlInboxRecipients(StudioDataSource source) : IInboxRecipients
{
    /// <inheritdoc />
    public async ValueTask<IReadOnlyList<Guid>> ResolveAsync(WorkspaceId workspace, IReadOnlyList<string> assignees, string permission, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(assignees);
        var (people, groups, roles) = Split(assignees, permission);
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var read = tx.Command("""
            SELECT m.user_id FROM prism_studio.workspace_members m
            WHERE m.workspace_id = @w AND (m.user_id = ANY(@people) OR m.role = ANY(@roles) OR EXISTS (
                SELECT 1 FROM prism_studio.group_members gm JOIN prism_studio.groups g ON g.id = gm.group_id
                WHERE gm.user_id = m.user_id AND g.display_name = ANY(@groups)))
            ORDER BY m.user_id
            """);
        read.Parameters.AddWithValue("w", workspace.Value);
        read.Parameters.AddWithValue("people", people.ToArray());
        read.Parameters.AddWithValue("roles", roles.ToArray());
        read.Parameters.AddWithValue("groups", groups.ToArray());
        var found = new List<Guid>();
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            found.Add(reader.GetGuid(0));
        }

        return found;
    }

    /// <summary>What assignees name: people by their identifier, groups by their name, and roles by their wire name; every role that gives the
    /// permission when they name no one or name the deciders' group.</summary>
    public static (IReadOnlyList<Guid> People, IReadOnlyList<string> Groups, IReadOnlyList<string> Roles) Split(IReadOnlyList<string> assignees, string permission)
    {
        ArgumentNullException.ThrowIfNull(assignees);
        var people = new List<Guid>();
        var groups = new List<string>();
        var roles = new List<string>();
        var everyone = assignees.Count == 0;
        foreach (var assignee in assignees)
        {
            var bare = assignee.StartsWith("user:", StringComparison.Ordinal) ? assignee[5..] : assignee;
            var group = assignee.StartsWith("group:", StringComparison.Ordinal) ? assignee[6..] : null;
            if (Guid.TryParse(bare, out var person))
            {
                people.Add(person);
            }
            else if (group is InboxAssignments.DecidersGroup || assignee == InboxAssignments.DecidersGroup)
            {
                everyone = true;
            }
            else if ((group ?? assignee) is { } named && named.StartsWith("role:", StringComparison.Ordinal))
            {
                roles.Add(WorkspaceRoles.TryParse(named[5..], out var role) ? role.ToWireName() : named[5..]);
            }
            else if (group is not null)
            {
                groups.Add(group);
            }
        }

        if (everyone)
        {
            roles.AddRange(Enum.GetValues<WorkspaceRole>().Where(r => PermissionMap.For(r).Contains(permission)).Select(r => r.ToWireName()));
        }

        return (people, groups, [.. roles.Distinct(StringComparer.Ordinal)]);
    }
}

/// <summary>A person's notifications and their choice of email (T11.2): the count and the list in Studio.</summary>
public sealed class NotificationService(INotificationStore store, IWorkspaceContext workspace, TimeProvider time)
{
    /// <summary>The caller's notifications.</summary>
    public async Task<Result<NotificationPage>> ListAsync(int limit, CancellationToken ct)
    {
        var person = Person();
        return person.IsFailure ? person.Error! : await store.ListAsync(workspace.RequireWorkspace(), person.Value, limit, ct);
    }

    /// <summary>Marks the caller's notifications read.</summary>
    public async Task<Result<NotificationPage>> ReadAsync(NotificationsReadBody? body, CancellationToken ct)
    {
        var person = Person();
        if (person.IsFailure)
        {
            return person.Error!;
        }

        if (body?.Ids is { Count: > 200 })
        {
            return new Error("studio.validation", "At most 200 notifications are marked read at once.", ErrorKind.Validation)
            {
                Fields = [new FieldError("ids", "too_many", "At most 200 notifications are marked read at once.")],
            };
        }

        await store.MarkReadAsync(workspace.RequireWorkspace(), person.Value, body?.Ids, time.GetUtcNow(), ct);
        return await store.ListAsync(workspace.RequireWorkspace(), person.Value, 50, ct);
    }

    /// <summary>The caller's choice of email.</summary>
    public async Task<Result<NotificationSettingsView>> SettingsAsync(CancellationToken ct)
    {
        var person = Person();
        return person.IsFailure ? person.Error! : new NotificationSettingsView(await store.EmailAllowedAsync(workspace.RequireWorkspace(), person.Value, ct));
    }

    /// <summary>Sets the caller's choice of email.</summary>
    public async Task<Result<NotificationSettingsView>> SetSettingsAsync(NotificationSettingsBody? body, CancellationToken ct)
    {
        var person = Person();
        if (person.IsFailure)
        {
            return person.Error!;
        }

        if (body?.Email is not { } email)
        {
            return new Error("studio.validation", "email is true or false.", ErrorKind.Validation) { Fields = [new FieldError("email", "required", "email is true or false.")] };
        }

        await store.SetEmailAsync(workspace.RequireWorkspace(), person.Value, email, time.GetUtcNow(), ct);
        return new NotificationSettingsView(email);
    }

    // A person's notifications are theirs: a key, an app or a service has none.
    private Result<Guid> Person()
    {
        var principal = workspace.RequirePrincipal();
        var subject = principal.Subject.StartsWith("user:", StringComparison.Ordinal) ? principal.Subject[5..] : principal.Subject;
        return !workspace.IsKey && principal.Kind == PrincipalKind.User && Guid.TryParse(subject, out var person)
            ? person
            : StudioErrors.Create(StudioErrors.AuthForbidden, "Notifications are for people: a key cannot read them.");
    }
}

/// <summary>The routes of a person's notifications (T11.2).</summary>
public sealed class NotificationEndpoints : IEndpointModule
{
    /// <inheritdoc />
    public void MapEndpoints(IEndpointRouteBuilder endpoints)
    {
        endpoints.MapWorkspaceGroup("notifications", "Inbox")
            .MapGet("/", async (NotificationService service, int? limit, CancellationToken ct) => (await service.ListAsync(limit ?? 50, ct)).ToHttpResult())
            .WithName("ListNotifications").WithSummary("The caller's notifications of the inbox, newest first, with how many are unread.")
            .Produces<NotificationPage>().ProducesProblem(StatusCodes.Status403Forbidden);
        endpoints.MapWorkspaceGroup("notifications:read", "Inbox")
            .MapPost("/", async (NotificationService service, [FromBody] NotificationsReadBody? body, CancellationToken ct) => (await service.ReadAsync(body, ct)).ToHttpResult())
            .WithName("ReadNotifications").WithSummary("Marks the caller's notifications read: those given, or all.")
            .Produces<NotificationPage>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
        var settings = endpoints.MapWorkspaceGroup("notifications/settings", "Inbox");
        settings.MapGet("/", async (NotificationService service, CancellationToken ct) => (await service.SettingsAsync(ct)).ToHttpResult())
            .WithName("GetNotificationSettings").WithSummary("Whether the caller is told of the inbox by email.")
            .Produces<NotificationSettingsView>().ProducesProblem(StatusCodes.Status403Forbidden);
        settings.MapPut("/", async (NotificationService service, [FromBody] NotificationSettingsBody? body, CancellationToken ct) => (await service.SetSettingsAsync(body, ct)).ToHttpResult())
            .WithName("SetNotificationSettings").WithSummary("Sets whether the caller is told of the inbox by email.")
            .Produces<NotificationSettingsView>().ProducesProblem(StatusCodes.Status400BadRequest).ProducesProblem(StatusCodes.Status403Forbidden);
    }
}

/// <summary>The job <c>mail</c> for the inbox (T11.2): an email to a person an item is for, if it still waits, with a link to the inbox and no
/// content of the request.</summary>
public sealed partial class InboxMailWorker(IJobQueue jobs, INotificationStore store, IServiceScopeFactory scopes, TimeProvider time,
    ILogger<InboxMailWorker> logger) : BackgroundService
{
    /// <summary>The queue.</summary>
    public const string Queue = "mail";

    /// <summary>The kind of its jobs.</summary>
    public const string Kind = "inbox.notification";

    private readonly string _worker = $"{Environment.MachineName}/{Guid.NewGuid():N}";

    /// <summary>Leases and sends one batch; how many jobs it took.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var leased = await jobs.LeaseAsync(Queue, _worker, 8, TimeSpan.FromMinutes(1), ct);
        foreach (var job in leased)
        {
            try
            {
                if (job.Kind == Kind && job.Workspace is { } workspace)
                {
                    using var scope = WorkspaceScope.Begin(new WorkspaceId(workspace));
                    await SendAsync(new WorkspaceId(workspace), job.Payload, ct);
                }

                await jobs.CompleteAsync(job.Id, _worker, CancellationToken.None);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, job.Id, exception.GetType().Name);
                await jobs.FailAsync(job.Id, _worker, job.Attempts < 5 ? time.GetUtcNow().AddMinutes(1) : null, CancellationToken.None);
            }
        }

        return leased.Count;
    }

    private async Task SendAsync(WorkspaceId workspace, JsonElement payload, CancellationToken ct)
    {
        var person = payload.GetProperty("user").GetGuid();
        var item = payload.GetProperty("item").GetString()!;
        if (!await store.StillWaitingAsync(workspace, person, item, ct) || !await store.EmailAllowedAsync(workspace, person, ct))
        {
            return;
        }

        await using var scope = scopes.CreateAsyncScope();
        if (scope.ServiceProvider.GetService<IInboxMail>() is { } mail)
        {
            await mail.SendAsync(person, await store.WorkspaceNameAsync(workspace, ct), payload.GetProperty("title").GetString() ?? string.Empty,
                $"w/{Uri.EscapeDataString(workspace.Value)}/inbox?item={Uri.EscapeDataString(item)}", ct);
        }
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
                LogFailed(logger, Guid.Empty, exception.GetType().Name);
                taken = 0;
            }

            if (taken == 0)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), time, stoppingToken);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "An inbox email of job {Job} failed ({Error}).")]
    private static partial void LogFailed(ILogger logger, Guid job, string error);
}
