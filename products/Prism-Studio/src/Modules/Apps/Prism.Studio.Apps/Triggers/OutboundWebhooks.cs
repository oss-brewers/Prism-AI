using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;
using NpgsqlTypes;
using Prism.Studio.Apps.Management;
using Prism.Studio.Infrastructure.Http;
using Prism.Studio.Infrastructure.Jobs;
using Prism.Studio.Infrastructure.Messaging;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Stores.PostgreSql.Security;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Triggers;

/// <summary>An outbound webhook of a workspace as its routes give it; its secret is shown once, when it is made or rotated.</summary>
public sealed record WebhookSubscriptionView
{
    /// <summary>The subscription.</summary>
    public required Guid Id { get; init; }

    /// <summary>Where the events go.</summary>
    public required string Url { get; init; }

    /// <summary>The events it takes.</summary>
    public required IReadOnlyList<string> Events { get; init; }

    /// <summary>What it is for.</summary>
    public string? Description { get; init; }

    /// <summary>Whether it is delivered to.</summary>
    public required bool Enabled { get; init; }

    /// <summary>Until when the secret before the last rotation also signs.</summary>
    public DateTimeOffset? PreviousSecretExpiresAt { get; init; }

    /// <summary>When it was made.</summary>
    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>When it last changed.</summary>
    public required DateTimeOffset UpdatedAt { get; init; }

    /// <summary>Its signing secret; only when it was made or rotated.</summary>
    public string? Secret { get; init; }
}

/// <summary>The body of <c>POST /webhook-subscriptions</c> and <c>PATCH /webhook-subscriptions/{id}</c>; on a change, what is absent stays.</summary>
public sealed record WebhookSubscriptionBody
{
    /// <summary>Where the events go: an absolute http or https address.</summary>
    public string? Url { get; init; }

    /// <summary>Some of studio.design.published, studio.run.failed, studio.approval.waiting and studio.app.live_changed.</summary>
    public IReadOnlyList<string>? Events { get; init; }

    /// <summary>What it is for.</summary>
    public string? Description { get; init; }

    /// <summary>Whether it is delivered to.</summary>
    public bool? Enabled { get; init; }
}

/// <summary>One delivery of an event to a subscription, with every attempt.</summary>
/// <param name="Id">The delivery.</param>
/// <param name="Event">The event's identifier.</param>
/// <param name="Type">The event's type.</param>
/// <param name="State">pending, delivered or failed.</param>
/// <param name="Attempts">The attempts so far.</param>
/// <param name="NextAttemptAt">When the next attempt is due, while pending.</param>
/// <param name="CreatedAt">When the event came.</param>
/// <param name="DeliveredAt">When an attempt succeeded.</param>
/// <param name="Log">Each attempt: when, the status it was answered with or the error, and how long it took.</param>
public sealed record WebhookDeliveryView(Guid Id, Guid Event, string Type, string State, int Attempts, DateTimeOffset? NextAttemptAt, DateTimeOffset CreatedAt,
    DateTimeOffset? DeliveredAt, JsonElement Log);

/// <summary>The outbound webhooks of a workspace (T9.4): administrators list, make, change, rotate and delete them, and read each one's delivery log.
/// The address passes the outbound guard when it is saved, as every outbound call of Studio's does.</summary>
public sealed class WebhookSubscriptionService(StudioDataSource source, IWorkspaceContext context, ProtectedSecretStore secrets, TimeProvider time,
    OutboundGuard? guard = null, OutboundHttpOptions? outbound = null)
{
    /// <summary>The events a subscription may take.</summary>
    public static readonly IReadOnlyList<string> Events = ["studio.design.published", "studio.run.failed", "studio.approval.waiting", "studio.app.live_changed"];

    /// <summary>The most subscriptions a workspace has.</summary>
    public const int MaxPerWorkspace = 25;

    /// <summary>The audit actions; the target kind.</summary>
    public const string CreatedAction = "studio.webhook_subscription.created", ChangedAction = "studio.webhook_subscription.changed",
        RotatedAction = "studio.webhook_subscription.rotated", DeletedAction = "studio.webhook_subscription.deleted", Target = "webhook_subscription";

    private const string Columns = "id, url, events, description, enabled, previous_expires_at, created_at, updated_at";

    /// <summary>The workspace's subscriptions, oldest first.</summary>
    public async Task<Result<Kernel.Paging.Page<WebhookSubscriptionView>>> ListAsync(CancellationToken ct)
    {
        if (Refused() is { } refused)
        {
            return refused;
        }

        await using var tx = await source.BeginForAsync(context.RequireWorkspace(), ct);
        await using var read = tx.Command($"SELECT {Columns} FROM prism_studio.webhook_subscriptions ORDER BY created_at, id");
        var views = new List<WebhookSubscriptionView>();
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            views.Add(View(reader));
        }

        return new Kernel.Paging.Page<WebhookSubscriptionView>(views, null);
    }

    /// <summary>One subscription.</summary>
    public async Task<Result<WebhookSubscriptionView>> GetAsync(Guid id, CancellationToken ct)
    {
        if (Refused() is { } refused)
        {
            return refused;
        }

        await using var tx = await source.BeginForAsync(context.RequireWorkspace(), ct);
        return await ReadAsync(tx, id, ct) is { } view ? view : NotFound();
    }

    /// <summary>Makes a subscription, answering with its secret once.</summary>
    public async Task<Result<WebhookSubscriptionView>> CreateAsync(WebhookSubscriptionBody? body, CancellationToken ct)
    {
        if (Refused() is { } refused)
        {
            return refused;
        }

        var settings = await CheckAsync(body ?? new WebhookSubscriptionBody(), null, ct);
        if (!settings.IsSuccess)
        {
            return settings.Error!;
        }

        var (url, events, description, enabled) = settings.Value;
        var principal = context.RequirePrincipal();
        var now = AppRecords.Micro(time.GetUtcNow());
        var id = Guid.CreateVersion7(now);
        var secret = TriggerSupport.NewSecret();
        var name = TriggerSupport.SecretName("outbound", id, now);
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        await using (var count = tx.Command("SELECT count(*) FROM prism_studio.webhook_subscriptions"))
        {
            if ((long)(await count.ExecuteScalarAsync(ct))! >= MaxPerWorkspace)
            {
                return AppRecords.Field("url", $"A workspace has at most {MaxPerWorkspace} outbound webhooks.", "limit");
            }
        }

        await TriggerSupport.WriteSecretAsync(tx, secrets, principal.Workspace, name, secret, "The signing secret of an outbound webhook.", now, ct);
        await using (var insert = tx.Command("""
            INSERT INTO prism_studio.webhook_subscriptions (id, workspace_id, url, events, description, secret_name, enabled, created_by, created_at, updated_at)
            VALUES (@id, @w, @url, @events, @description, @secret, @enabled, @by, @now, @now)
            """))
        {
            insert.Parameters.AddWithValue("id", id);
            insert.Parameters.AddWithValue("w", principal.Workspace.Value);
            insert.Parameters.AddWithValue("url", url);
            insert.Parameters.Add(new NpgsqlParameter("events", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = events.ToArray() });
            insert.Parameters.Add(new NpgsqlParameter("description", NpgsqlDbType.Text) { Value = (object?)description ?? DBNull.Value });
            insert.Parameters.AddWithValue("secret", name);
            insert.Parameters.AddWithValue("enabled", enabled);
            insert.Parameters.AddWithValue("by", AppRecords.PersonOf(principal));
            insert.Parameters.AddWithValue("now", now);
            await insert.ExecuteNonQueryAsync(ct);
        }

        await TriggerSupport.AuditAsync(tx, principal, CreatedAction, Target, id.ToString("D"),
            new Dictionary<string, string> { ["url"] = url, ["events"] = string.Join(',', events) }, now, ct);
        var view = (await ReadAsync(tx, id, ct))!;
        await tx.CommitAsync(ct);
        return view with { Secret = secret };
    }

    /// <summary>Changes a subscription; what the body leaves out stays.</summary>
    public async Task<Result<WebhookSubscriptionView>> UpdateAsync(Guid id, WebhookSubscriptionBody? body, CancellationToken ct)
    {
        if (Refused() is { } refused)
        {
            return refused;
        }

        var principal = context.RequirePrincipal();
        WebhookSubscriptionView? current;
        await using (var read = await source.BeginForAsync(principal.Workspace, ct))
        {
            current = await ReadAsync(read, id, ct);
        }

        if (current is null)
        {
            return NotFound();
        }

        var settings = await CheckAsync(body ?? new WebhookSubscriptionBody(), current, ct);
        if (!settings.IsSuccess)
        {
            return settings.Error!;
        }

        var (url, events, description, enabled) = settings.Value;
        var now = AppRecords.Micro(time.GetUtcNow());
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        await using (var update = tx.Command("""
            UPDATE prism_studio.webhook_subscriptions SET url = @url, events = @events, description = @description, enabled = @enabled, updated_at = @now WHERE id = @id
            """))
        {
            update.Parameters.AddWithValue("id", id);
            update.Parameters.AddWithValue("url", url);
            update.Parameters.Add(new NpgsqlParameter("events", NpgsqlDbType.Array | NpgsqlDbType.Text) { Value = events.ToArray() });
            update.Parameters.Add(new NpgsqlParameter("description", NpgsqlDbType.Text) { Value = (object?)description ?? DBNull.Value });
            update.Parameters.AddWithValue("enabled", enabled);
            update.Parameters.AddWithValue("now", now);
            if (await update.ExecuteNonQueryAsync(ct) == 0)
            {
                return NotFound();
            }
        }

        await TriggerSupport.AuditAsync(tx, principal, ChangedAction, Target, id.ToString("D"),
            new Dictionary<string, string> { ["url"] = url, ["events"] = string.Join(',', events), ["enabled"] = enabled ? "true" : "false" }, now, ct);
        var view = (await ReadAsync(tx, id, ct))!;
        await tx.CommitAsync(ct);
        return view;
    }

    /// <summary>Makes a new signing secret, shown once; for the overlap both sign each delivery, so that the receiver can change over.</summary>
    public async Task<Result<WebhookSubscriptionView>> RotateAsync(Guid id, RotateBody? body, CancellationToken ct)
    {
        if (Refused() is { } refused)
        {
            return refused;
        }

        var overlap = body?.OverlapSeconds ?? 86_400;
        if (overlap is < 0 or > 604_800)
        {
            return AppRecords.Field("overlapSeconds", "The overlap is 0 to 604,800 seconds.");
        }

        var principal = context.RequirePrincipal();
        var now = AppRecords.Micro(time.GetUtcNow());
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        string current;
        string? previous;
        await using (var read = tx.Command("SELECT secret_name, previous_secret_name FROM prism_studio.webhook_subscriptions WHERE id = @id FOR UPDATE"))
        {
            read.Parameters.AddWithValue("id", id);
            await using var reader = await read.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return NotFound();
            }

            (current, previous) = (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1));
        }

        var secret = TriggerSupport.NewSecret();
        var name = TriggerSupport.SecretName("outbound", id, now);
        await TriggerSupport.WriteSecretAsync(tx, secrets, principal.Workspace, name, secret, "The signing secret of an outbound webhook.", now, ct);
        await TriggerSupport.DeleteSecretAsync(tx, principal.Workspace, previous, ct);
        if (overlap == 0)
        {
            await TriggerSupport.DeleteSecretAsync(tx, principal.Workspace, current, ct);
        }

        await using (var update = tx.Command("""
            UPDATE prism_studio.webhook_subscriptions SET secret_name = @secret, previous_secret_name = @previous, previous_expires_at = @expires, updated_at = @now
             WHERE id = @id
            """))
        {
            update.Parameters.AddWithValue("id", id);
            update.Parameters.AddWithValue("secret", name);
            update.Parameters.Add(new NpgsqlParameter("previous", NpgsqlDbType.Text) { Value = overlap == 0 ? DBNull.Value : current });
            update.Parameters.Add(new NpgsqlParameter("expires", NpgsqlDbType.TimestampTz) { Value = overlap == 0 ? DBNull.Value : now.AddSeconds(overlap) });
            update.Parameters.AddWithValue("now", now);
            await update.ExecuteNonQueryAsync(ct);
        }

        await TriggerSupport.AuditAsync(tx, principal, RotatedAction, Target, id.ToString("D"),
            new Dictionary<string, string> { ["overlapSeconds"] = overlap.ToString(CultureInfo.InvariantCulture) }, now, ct);
        var view = (await ReadAsync(tx, id, ct))!;
        await tx.CommitAsync(ct);
        return view with { Secret = secret };
    }

    /// <summary>Deletes a subscription, its secrets and its deliveries.</summary>
    public async Task<Result<bool>> DeleteAsync(Guid id, CancellationToken ct)
    {
        if (Refused() is { } refused)
        {
            return refused;
        }

        var principal = context.RequirePrincipal();
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        string? current, previous;
        await using (var delete = tx.Command("DELETE FROM prism_studio.webhook_subscriptions WHERE id = @id RETURNING secret_name, previous_secret_name"))
        {
            delete.Parameters.AddWithValue("id", id);
            await using var reader = await delete.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return NotFound();
            }

            (current, previous) = (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1));
        }

        await TriggerSupport.DeleteSecretAsync(tx, principal.Workspace, current, ct);
        await TriggerSupport.DeleteSecretAsync(tx, principal.Workspace, previous, ct);
        await TriggerSupport.AuditAsync(tx, principal, DeletedAction, Target, id.ToString("D"), new Dictionary<string, string>(), AppRecords.Micro(time.GetUtcNow()), ct);
        await tx.CommitAsync(ct);
        return true;
    }

    /// <summary>A subscription's deliveries, newest first, each with its attempts.</summary>
    public async Task<Result<Kernel.Paging.Page<WebhookDeliveryView>>> DeliveriesAsync(Guid id, int limit, CancellationToken ct)
    {
        if (Refused() is { } refused)
        {
            return refused;
        }

        await using var tx = await source.BeginForAsync(context.RequireWorkspace(), ct);
        if (await ReadAsync(tx, id, ct) is null)
        {
            return NotFound();
        }

        await using var read = tx.Command("""
            SELECT id, event_id, event_type, state, attempts, next_attempt_at, created_at, delivered_at, log::text FROM prism_studio.webhook_deliveries
             WHERE subscription_id = @id ORDER BY created_at DESC, id DESC LIMIT @limit
            """);
        read.Parameters.AddWithValue("id", id);
        read.Parameters.AddWithValue("limit", limit);
        var views = new List<WebhookDeliveryView>();
        await using var reader = await read.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var state = reader.GetString(3);
            views.Add(new WebhookDeliveryView(reader.GetGuid(0), reader.GetGuid(1), reader.GetString(2), state, reader.GetInt32(4),
                state == "pending" ? reader.GetFieldValue<DateTimeOffset>(5) : null, reader.GetFieldValue<DateTimeOffset>(6),
                reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7), JsonElement.Parse(reader.GetString(8))));
        }

        return new Kernel.Paging.Page<WebhookDeliveryView>(views, null);
    }

    // Administrators of the workspace manage its outbound webhooks.
    private Error? Refused() =>
        context.Holds(Permission.ManagePolicy) ? null : AppRecords.Forbidden("workspace.manage_webhooks");

    private static Error NotFound() => StudioErrors.Create(StudioErrors.NotFound, "There is no such outbound webhook.");

    private async Task<Result<(string Url, IReadOnlyList<string> Events, string? Description, bool Enabled)>> CheckAsync(WebhookSubscriptionBody body,
        WebhookSubscriptionView? current, CancellationToken ct)
    {
        var fields = new List<FieldError>();
        var url = body.Url?.Trim() ?? current?.Url;
        if (url is null || url.Length > 2000 || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") || !string.IsNullOrEmpty(uri.UserInfo))
        {
            fields.Add(new FieldError("url", "invalid", "The address is an absolute http or https address without credentials."));
        }
        else
        {
            // The outbound guard at registration: an address that resolves only to private ones is refused unless the operator allowed its host.
            var check = guard ?? new OutboundGuard(outbound ?? new OutboundHttpOptions());
            try
            {
                await check.CheckAsync(uri.IdnHost, ct);
            }
            catch (OutboundBlockedException blocked)
            {
                fields.Add(new FieldError("url", "blocked", blocked.Message));
            }
            catch (System.Net.Sockets.SocketException)
            {
                // A host that does not resolve now is left to the guard of each delivery.
            }
        }

        var events = body.Events?.Select(e => e.Trim()).Distinct(StringComparer.Ordinal).ToArray() ?? [.. current?.Events ?? []];
        if (events.Length == 0 || events.Any(e => !Events.Contains(e)))
        {
            fields.Add(new FieldError("events", "invalid", $"The events are some of {string.Join(", ", Events)}."));
        }

        var description = body.Description is null ? current?.Description : (body.Description.Trim().Length == 0 ? null : body.Description.Trim());
        if (description is { Length: > 500 })
        {
            fields.Add(new FieldError("description", "invalid", "A description has at most 500 characters."));
        }

        if (fields.Count > 0)
        {
            return new Error("studio.validation", "The outbound webhook is not valid.", ErrorKind.Validation) { Fields = fields };
        }

        return (url!, events, description, body.Enabled ?? current?.Enabled ?? true);
    }

    private static async Task<WebhookSubscriptionView?> ReadAsync(StudioTransaction tx, Guid id, CancellationToken ct)
    {
        await using var read = tx.Command($"SELECT {Columns} FROM prism_studio.webhook_subscriptions WHERE id = @id");
        read.Parameters.AddWithValue("id", id);
        await using var reader = await read.ExecuteReaderAsync(ct);
        return await reader.ReadAsync(ct) ? View(reader) : null;
    }

    private static WebhookSubscriptionView View(NpgsqlDataReader r) => new()
    {
        Id = r.GetGuid(0),
        Url = r.GetString(1),
        Events = r.GetFieldValue<string[]>(2),
        Description = r.IsDBNull(3) ? null : r.GetString(3),
        Enabled = r.GetBoolean(4),
        PreviousSecretExpiresAt = r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5),
        CreatedAt = r.GetFieldValue<DateTimeOffset>(6),
        UpdatedAt = r.GetFieldValue<DateTimeOffset>(7),
    };
}

/// <summary>Takes the four events outbound webhooks carry from the outbox (L11, section 3: <c>outbox-dispatch</c>) and makes a delivery of each for every
/// enabled subscription of its workspace that takes it. The unique index on the subscription and the event makes a redelivered event one delivery.</summary>
public sealed class OutboundWebhookHandler(StudioDataSource source, TimeProvider time) : IIntegrationEventHandler
{
    /// <inheritdoc />
    public IReadOnlyCollection<string> Types => [.. WebhookSubscriptionService.Events];

    /// <inheritdoc />
    public async ValueTask HandleAsync(OutboxMessage message, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(message);
        if (message.Workspace is not { Length: > 0 } slug)
        {
            return;
        }

        var workspace = new WorkspaceId(slug);
        var payload = new JsonObject
        {
            ["id"] = message.Id.ToString("D"),
            ["type"] = message.Type,
            ["occurredAt"] = message.OccurredAt.ToString("O", CultureInfo.InvariantCulture),
            ["workspace"] = workspace.Value,
            ["data"] = JsonNode.Parse(message.Payload.GetRawText()),
        };
        var now = time.GetUtcNow();
        await using var tx = await source.BeginForAsync(workspace, ct);
        await using var insert = tx.Command("""
            INSERT INTO prism_studio.webhook_deliveries (id, workspace_id, subscription_id, event_id, event_type, payload, next_attempt_at, created_at)
            SELECT gen_random_uuid(), s.workspace_id, s.id, @event, @type, @payload, @now, @now
              FROM prism_studio.webhook_subscriptions s
             WHERE s.enabled AND @type = ANY (s.events)
            ON CONFLICT (subscription_id, event_id) DO NOTHING
            """);
        insert.Parameters.AddWithValue("event", message.Id);
        insert.Parameters.AddWithValue("type", message.Type);
        insert.Parameters.AddWithValue("payload", NpgsqlDbType.Jsonb, payload.ToJsonString());
        insert.Parameters.AddWithValue("now", now);
        await insert.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }
}

/// <summary>Sends a signed delivery to its subscriber. The default is the guarded HTTP client of Studio's outbound calls; a test puts its own in.</summary>
public interface IWebhookTransport
{
    /// <summary>Sends a request; the status it was answered with.</summary>
    Task<int> SendAsync(HttpRequestMessage request, CancellationToken ct);
}

/// <summary>Sends deliveries through the guarded client (STU-SEC-3): every connection checked by the outbound guard, within the call's time limit.</summary>
public sealed class GuardedWebhookTransport(GuardedHttpClientFactory? factory = null, OutboundHttpOptions? options = null) : IWebhookTransport, IDisposable
{
    private readonly GuardedHttpClientFactory _factory = factory ?? new GuardedHttpClientFactory(options ?? new OutboundHttpOptions());
    private readonly bool _owned = factory is null;

    /// <summary>How long one attempt may take.</summary>
    public static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    /// <inheritdoc />
    public async Task<int> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        using var client = _factory.CreateClient();
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Timeout);
        using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
        return (int)response.StatusCode;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_owned)
        {
            _factory.Dispose();
        }
    }
}

/// <summary>Delivers outbound webhooks (T9.4), every second under the lease <c>webhook-delivery</c>: each due delivery is posted to its subscription's
/// address with <c>X-Prism-Signature: t=&lt;unix seconds&gt;,v1=&lt;hex&gt;</c> (HMAC-SHA256 over <c>&lt;t&gt;.&lt;body&gt;</c>, one <c>v1</c> for each
/// secret during a rotation), <c>X-Prism-Event</c> and <c>X-Prism-Delivery</c>. A 2xx answer delivers it; anything else is tried again after 10 s, 30 s,
/// 2 min, 10 min, 30 min, 1 h and 3 h, and then it has failed. Every attempt is in its log.</summary>
public sealed partial class OutboundWebhookDelivery(StudioDataSource source, SystemScope system, ProtectedSecretStore secrets, IWebhookTransport transport, TimeProvider time,
    ILogger<OutboundWebhookDelivery> logger)
{
    /// <summary>The lease.</summary>
    public const string LeaseName = "webhook-delivery";

    /// <summary>The waits before each attempt after the first; the attempts are one more than these.</summary>
    public static readonly IReadOnlyList<TimeSpan> Backoff =
        [TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(2), TimeSpan.FromMinutes(10), TimeSpan.FromMinutes(30), TimeSpan.FromHours(1), TimeSpan.FromHours(3)];

    /// <summary>Attempts the due deliveries once; how many it attempted.</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        var due = new List<(Guid Id, WorkspaceId Workspace)>();
        using (system.Begin(LeaseName))
        {
            await using var tx = await source.BeginAsync(ct);
            await using var read = tx.Command("""
                SELECT id, workspace_id FROM prism_studio.webhook_deliveries WHERE state = 'pending' AND next_attempt_at <= @now ORDER BY next_attempt_at LIMIT 50
                """);
            read.Parameters.AddWithValue("now", time.GetUtcNow());
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                due.Add((reader.GetGuid(0), new WorkspaceId(reader.GetString(1))));
            }
        }

        var attempted = 0;
        foreach (var (id, workspace) in due)
        {
            if (await AttemptAsync(workspace, id, ct))
            {
                attempted++;
            }
        }

        return attempted;
    }

    // One attempt of one delivery, its row locked so that no other instance attempts it at once.
    private async Task<bool> AttemptAsync(WorkspaceId workspace, Guid id, CancellationToken ct)
    {
        await using var tx = await source.BeginForAsync(workspace, ct);
        string type, payload, url, secretName;
        string? previousName;
        DateTimeOffset? previousExpires;
        int attempts;
        Guid eventId;
        await using (var read = tx.Command("""
            SELECT d.event_type, d.payload::text, d.attempts, d.event_id, s.url, s.secret_name, s.previous_secret_name, s.previous_expires_at
              FROM prism_studio.webhook_deliveries d JOIN prism_studio.webhook_subscriptions s ON s.id = d.subscription_id
             WHERE d.id = @id AND d.state = 'pending' AND d.next_attempt_at <= @now
               FOR UPDATE OF d SKIP LOCKED
            """))
        {
            read.Parameters.AddWithValue("id", id);
            read.Parameters.AddWithValue("now", time.GetUtcNow());
            await using var reader = await read.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct))
            {
                return false;
            }

            (type, payload, attempts, eventId, url, secretName) = (reader.GetString(0), reader.GetString(1), reader.GetInt32(2), reader.GetGuid(3), reader.GetString(4), reader.GetString(5));
            previousName = reader.IsDBNull(6) ? null : reader.GetString(6);
            previousExpires = reader.IsDBNull(7) ? null : reader.GetFieldValue<DateTimeOffset>(7);
        }

        var now = time.GetUtcNow();
        var keys = new List<string>();
        if (await secrets.ReadAsync(workspace, secretName, ct) is { } current)
        {
            keys.Add(current);
        }

        if (previousName is not null && previousExpires > now && await secrets.ReadAsync(workspace, previousName, ct) is { } before)
        {
            keys.Add(before);
        }

        var body = Encoding.UTF8.GetBytes(payload);
        int? status = null;
        string? error = null;
        var watch = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new ByteArrayContent(body) };
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            request.Headers.TryAddWithoutValidation(WebhookSecurity.SignatureHeader, TriggerSupport.SignatureHeader(keys, now.ToUnixTimeSeconds(), body));
            request.Headers.TryAddWithoutValidation("X-Prism-Event", type);
            request.Headers.TryAddWithoutValidation("X-Prism-Delivery", id.ToString("D"));
            request.Headers.TryAddWithoutValidation("User-Agent", "PrismStudio-Webhooks/1.0");
            status = await transport.SendAsync(request, ct);
        }
        catch (Exception failure) when (failure is HttpRequestException or TaskCanceledException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            error = failure is OutboundBlockedException ? "blocked" : failure.GetType().Name;
        }

        var delivered = status is >= 200 and < 300;
        attempts++;
        var entry = new JsonObject
        {
            ["attempt"] = attempts,
            ["at"] = now.ToString("O", CultureInfo.InvariantCulture),
            ["status"] = status,
            ["error"] = error,
            ["durationMs"] = watch.ElapsedMilliseconds,
        };
        var failed = !delivered && attempts > Backoff.Count;
        await using (var update = tx.Command("""
            UPDATE prism_studio.webhook_deliveries
               SET attempts = @attempts, state = @state, next_attempt_at = @next, delivered_at = @delivered, log = log || jsonb_build_array(@entry::jsonb)
             WHERE id = @id
            """))
        {
            update.Parameters.AddWithValue("id", id);
            update.Parameters.AddWithValue("attempts", attempts);
            update.Parameters.AddWithValue("state", delivered ? "delivered" : failed ? "failed" : "pending");
            update.Parameters.AddWithValue("next", delivered || failed ? now : now + Backoff[attempts - 1]);
            update.Parameters.Add(new NpgsqlParameter("delivered", NpgsqlDbType.TimestampTz) { Value = delivered ? now : DBNull.Value });
            update.Parameters.AddWithValue("entry", entry.ToJsonString());
            await update.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
        if (!delivered)
        {
            LogUndelivered(logger, eventId, attempts, status?.ToString(CultureInfo.InvariantCulture) ?? error ?? "unknown");
        }

        return true;
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The event {Event} was not delivered to an outbound webhook at attempt {Attempt} ({Outcome}).")]
    private static partial void LogUndelivered(ILogger logger, Guid @event, int attempt, string outcome);
}

/// <summary>Runs the delivery of outbound webhooks every second under its lease, and the event triggers' reconciliation is its own service.</summary>
public sealed partial class OutboundWebhookService(ILeaseStore leases, OutboundWebhookDelivery delivery, TimeProvider time, ILogger<OutboundWebhookService> logger) : BackgroundService
{
    private readonly string _holder = $"{Environment.MachineName}/{Guid.NewGuid():N}";

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (await leases.TryAcquireAsync(OutboundWebhookDelivery.LeaseName, _holder, TimeSpan.FromSeconds(30), stoppingToken))
                {
                    await delivery.RunOnceAsync(stoppingToken);
                }
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                LogFailed(logger, exception.GetType().Name);
            }

            await Task.Delay(TimeSpan.FromSeconds(1), time, stoppingToken);
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "A pass of the outbound webhooks' delivery failed ({Error}).")]
    private static partial void LogFailed(ILogger logger, string error);
}
