using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Prism.Studio.Apps.Management;
using Prism.Studio.Apps.Running;
using Prism.Studio.Infrastructure.Tenancy;
using Prism.Studio.Stores.PostgreSql;
using Prism.Studio.Workspaces;

namespace Prism.Studio.Apps.Triggers;

/// <summary>An app's event trigger as its routes give it.</summary>
/// <param name="Topic">The topic it starts on, such as <c>orders.placed</c>; <c>*</c> matches one segment and <c>#</c> the rest.</param>
public sealed record EventTriggerView(string? Topic);

/// <summary>The body of <c>PUT …/apps/{app}/event</c>.</summary>
public sealed record EventTriggerBody
{
    /// <summary>The topic; null or empty to start on none.</summary>
    public string? Topic { get; init; }
}

/// <summary>The topic an app of a flow starts on (T9.4; L07, section 7.3), kept in the app's settings as <c>event.topic</c>. Whoever may edit the app
/// sets it; the change is audited and the subscriptions follow it within their next reconciliation.</summary>
public sealed class EventTriggerService(StudioDataSource source, IWorkspaceContext context, IPermissionService permissions, TimeProvider time)
{
    /// <summary>The audit action of a changed topic.</summary>
    public const string ChangedAction = "studio.app.event_changed";

    /// <summary>The app's topic.</summary>
    public async Task<Result<EventTriggerView>> GetAsync(string app, CancellationToken ct)
    {
        var found = await AppRecords.RequireAsync(source, context, permissions, app, Permission.Read, ct);
        return found.IsSuccess ? new EventTriggerView(EventTriggers.TopicOf(found.Value!.App.Settings)) : found.Error!;
    }

    /// <summary>Sets the app's topic, or clears it. Only an app of a flow starts on an event.</summary>
    public async Task<Result<EventTriggerView>> SetAsync(string app, EventTriggerBody? body, CancellationToken ct)
    {
        var found = await AppRecords.RequireAsync(source, context, permissions, app, Permission.Edit, ct);
        if (!found.IsSuccess)
        {
            return found.Error!;
        }

        var topic = string.IsNullOrWhiteSpace(body?.Topic) ? null : body.Topic.Trim();
        if (topic is not null && !EventTriggers.IsTopic(topic))
        {
            return AppRecords.Field("topic", "A topic is dot-separated segments of letters, digits, hyphens and underscores, or * and #; at most 200 characters.");
        }

        if (topic is not null && !EventTriggers.IsFlow(found.Value!))
        {
            return AppRecords.Field("topic", "Only an app of a flow starts on an event.", "kind");
        }

        var principal = context.RequirePrincipal();
        var now = AppRecords.Micro(time.GetUtcNow());
        await using var tx = await source.BeginForAsync(principal.Workspace, ct);
        var settings = found.Value!.App.Settings.ValueKind == JsonValueKind.Object ? JsonObject.Create(found.Value.App.Settings)! : [];
        if (topic is null)
        {
            settings.Remove("event");
        }
        else
        {
            settings["event"] = new JsonObject { ["topic"] = topic };
        }

        await using (var update = tx.Command("UPDATE prism_studio.apps SET settings = @settings, updated_at = @now WHERE id = @id"))
        {
            update.Parameters.AddWithValue("id", found.Value.App.Id);
            update.Parameters.AddWithValue("settings", NpgsqlTypes.NpgsqlDbType.Jsonb, settings.ToJsonString());
            update.Parameters.AddWithValue("now", now);
            await update.ExecuteNonQueryAsync(ct);
        }

        await TriggerSupport.AuditAsync(tx, principal, ChangedAction, ResourceKinds.App, found.Value.App.Id.ToString("D"),
            new Dictionary<string, string> { ["topic"] = topic ?? string.Empty }, now, ct);
        await tx.CommitAsync(ct);
        return new EventTriggerView(topic);
    }
}

/// <summary>The event triggers (L07, section 7.3): every 15 seconds the apps that name a topic, are enabled and live, are read across workspaces, and a
/// subscription through the run plane is kept for each, in a group of its own so that one instance takes each event where the transport allows it.
/// An event starts the app's run as its own principal with the event as the input and the key <c>event:&lt;id&gt;</c>, so an event delivered twice
/// starts one run. STU-DEP-2: when Prism AI Workflow accepts triggers on definitions from a source, the subscription moves into the flow plan.</summary>
public sealed partial class EventTriggers(StudioDataSource source, SystemScope system, IAppRunner runner, ILogger<EventTriggers> logger, Planes.IRunPlane? runs = null)
    : BackgroundService
{
    private readonly Dictionary<Guid, (WorkspaceId Workspace, string Topic, IAsyncDisposable Handle)> _subscriptions = [];
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>How often the subscriptions are reconciled with the apps.</summary>
    public static readonly TimeSpan Period = TimeSpan.FromSeconds(15);

    /// <summary>The group of an app's subscription.</summary>
    public static string GroupOf(Guid app) => $"prism-studio.event-trigger.{app:N}";

    /// <summary>The idempotency key of an event's run.</summary>
    public static string KeyOf(string eventId) => "event:" + eventId;

    /// <summary>The topic an app's settings name; null for none.</summary>
    public static string? TopicOf(JsonElement settings) =>
        settings.ValueKind == JsonValueKind.Object && settings.TryGetProperty("event", out var e) && e.ValueKind == JsonValueKind.Object
        && e.TryGetProperty("topic", out var t) && t.ValueKind == JsonValueKind.String && t.GetString() is { Length: > 0 } topic ? topic : null;

    /// <summary>Whether a text is a topic or a topic's pattern.</summary>
    public static bool IsTopic(string topic) =>
        topic.Length <= 200 && topic.Split('.').All(s => s is "*" or "#" || (s.Length > 0 && s.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_')));

    /// <summary>Whether an app serves a flow: its design is one, or the development command published a workflow as its entry.</summary>
    internal static bool IsFlow(AppRecord record) =>
        record.DesignKind == "flow"
        || (record.App.Settings.ValueKind == JsonValueKind.Object && record.App.Settings.TryGetProperty("entry", out var entry)
            && entry.TryGetProperty("kind", out var kind) && kind.GetString() == "workflow");

    /// <summary>The apps whose topic is subscribed now, with it.</summary>
    public IReadOnlyDictionary<Guid, string> Subscribed => _subscriptions.ToDictionary(s => s.Key, s => s.Value.Topic);

    /// <summary>Brings the subscriptions in line with the apps: a new topic is subscribed, a changed one subscribed again, a gone one ended. The number
    /// of subscriptions it made.</summary>
    public async Task<int> ReconcileAsync(CancellationToken ct)
    {
        if (runs is not Planes.IRunEventSubscriptions events)
        {
            return 0;
        }

        var wanted = new Dictionary<Guid, (WorkspaceId Workspace, string Topic)>();
        using (system.Begin("event-triggers"))
        {
            await using var tx = await source.BeginAsync(ct);
            await using var read = tx.Command("""
                SELECT id, workspace_id, settings->'event'->>'topic' FROM prism_studio.apps
                 WHERE state = 'enabled' AND live_version IS NOT NULL AND settings->'event'->>'topic' IS NOT NULL
                """);
            await using var reader = await read.ExecuteReaderAsync(ct);
            while (await reader.ReadAsync(ct))
            {
                wanted[reader.GetGuid(0)] = (new WorkspaceId(reader.GetString(1)), reader.GetString(2));
            }
        }

        await _gate.WaitAsync(ct);
        try
        {
            foreach (var (app, held) in _subscriptions.ToList())
            {
                if (!wanted.TryGetValue(app, out var want) || want.Topic != held.Topic || want.Workspace != held.Workspace)
                {
                    await held.Handle.DisposeAsync();
                    _subscriptions.Remove(app);
                }
            }

            var made = 0;
            foreach (var (app, want) in wanted.Where(w => !_subscriptions.ContainsKey(w.Key)))
            {
                try
                {
                    var subscriber = new Principal(want.Workspace, "system:event-triggers", PrincipalKind.System);
                    var handle = await events.SubscribeEventsAsync(subscriber, want.Topic, GroupOf(app), (item, token) => StartAsync(want.Workspace, app, item, token), ct);
                    _subscriptions[app] = (want.Workspace, want.Topic, handle);
                    made++;
                }
                catch (Planes.PlaneException failure)
                {
                    LogUnsubscribed(logger, app, failure.Error.Code);
                }
            }

            return made;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Starts an app's run for an event: detached, as the app's own principal, with the key <c>event:&lt;id&gt;</c>. A refusal of the app (it is
    /// disabled, not live, or limited) is logged and not asked again; a failure of the run plane asks for the event again.</summary>
    public async ValueTask StartAsync(WorkspaceId workspace, Guid app, Planes.FlowDomainEvent item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        var started = await runner.StartAsync(new AppRunRequest(AppRef.ById(app), TriggerSupport.CallerFor(workspace, app), InputOf(item))
        {
            Trigger = RunTrigger.Event,
            Detached = true,
            IdempotencyKey = KeyOf(item.Id),
        }, ct);
        if (started.IsFailure)
        {
            if (started.Error!.Kind is ErrorKind.Unavailable)
            {
                throw new Planes.PlaneException(started.Error);
            }

            LogRefused(logger, app, item.Id, started.Error.Code);
        }
    }

    /// <summary>An event as a run's input: its payload as the fields, with the event's identifier, topic and correlation key beside them.</summary>
    public static AppInput InputOf(Planes.FlowDomainEvent item)
    {
        ArgumentNullException.ThrowIfNull(item);
        var input = TriggerSupport.InputOf(item.Payload);
        var fields = new JsonObject
        {
            ["event"] = new JsonObject { ["id"] = item.Id, ["topic"] = item.Topic, ["correlationKey"] = item.CorrelationKey },
            ["payload"] = JsonNode.Parse(item.Payload.GetRawText()),
        };
        if (item.Payload.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in item.Payload.EnumerateObject())
            {
                fields[property.Name] ??= JsonNode.Parse(property.Value.GetRawText());
            }
        }

        return input with { Fields = JsonSerializer.SerializeToElement(fields) };
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await ReconcileAsync(stoppingToken);
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    LogFailed(logger, exception.GetType().Name);
                }

                await Task.Delay(Period, stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            foreach (var (Workspace, Topic, Handle) in _subscriptions.Values)
            {
                await Handle.DisposeAsync();
            }

            _subscriptions.Clear();
        }
    }

    /// <inheritdoc />
    public override void Dispose()
    {
        _gate.Dispose();
        base.Dispose();
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The app {App} could not subscribe to its topic ({Code}); the next reconciliation tries again.")]
    private static partial void LogUnsubscribed(ILogger logger, Guid app, string code);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The event {Event} did not start a run of the app {App} ({Code}).")]
    private static partial void LogRefused(ILogger logger, Guid app, string @event, string code);

    [LoggerMessage(EventId = 3, Level = LogLevel.Warning, Message = "A reconciliation of the event triggers failed ({Error}).")]
    private static partial void LogFailed(ILogger logger, string error);
}
