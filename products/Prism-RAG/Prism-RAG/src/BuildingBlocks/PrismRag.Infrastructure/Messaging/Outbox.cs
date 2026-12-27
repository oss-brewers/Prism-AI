using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using PrismRag.Abstractions.Messaging;
using PrismRag.Infrastructure.Persistence;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Domain;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Messaging;

/// <summary>
/// A message waiting to leave the database: an integration event for the bus or a job for the queue (design
/// document 02, section 8.1). It is written in the same transaction as the change that caused it, so the change
/// and the message happen together or not at all.
/// </summary>
public sealed class OutboxMessage
{
    /// <summary>The kind of a message that is an integration event.</summary>
    public const string EventKind = "event";

    /// <summary>The kind of a message that is a job.</summary>
    public const string JobKind = "job";

    /// <summary>The kind of a message that carries an audit record to the audit sink (C3.5).</summary>
    public const string AuditKind = "audit";

    /// <summary>Creates a message.</summary>
    public OutboxMessage(Guid id, string kind, string type, string? destination, string payload, WorkspaceId? workspaceId, string? traceParent, string orderingKey, DateTimeOffset occurredAt)
    {
        Id = id;
        Kind = kind;
        Type = type;
        Destination = destination;
        Payload = payload;
        WorkspaceId = workspaceId;
        TraceParent = traceParent;
        OrderingKey = orderingKey;
        OccurredAt = occurredAt;
        NextAttemptAt = occurredAt;
    }

    /// <summary>The message's id, which becomes the integration event's id: what consumers de-duplicate on.</summary>
    public Guid Id { get; private set; }

    /// <summary>The order of writing. Messages of one ordering key leave in this order.</summary>
    public long Sequence { get; private set; }

    /// <summary><see cref="EventKind"/> or <see cref="JobKind"/>.</summary>
    public string Kind { get; private set; }

    /// <summary>The event type, or the job type.</summary>
    public string Type { get; private set; }

    /// <summary>The queue of a job; null for an event.</summary>
    public string? Destination { get; private set; }

    /// <summary>The payload as JSON.</summary>
    public string Payload { get; private set; }

    /// <summary>The workspace the message belongs to, carried to its consumers.</summary>
    public WorkspaceId? WorkspaceId { get; private set; }

    /// <summary>The W3C trace context of the change, so that consumers continue its trace.</summary>
    public string? TraceParent { get; private set; }

    /// <summary>Messages with the same key leave in the order they were written: the aggregate's type and id, or a job's id.</summary>
    public string OrderingKey { get; private set; }

    /// <summary>When the change happened.</summary>
    public DateTimeOffset OccurredAt { get; private set; }

    /// <summary>When the dispatcher may try next.</summary>
    public DateTimeOffset NextAttemptAt { get; private set; }

    /// <summary>How many times the dispatcher has tried.</summary>
    public int Attempts { get; private set; }

    /// <summary>When the message left, or null.</summary>
    public DateTimeOffset? DispatchedAt { get; private set; }

    /// <summary>When the dispatcher gave up on it, or null.</summary>
    public DateTimeOffset? DeadAt { get; private set; }

    /// <summary>Why the last attempt failed.</summary>
    public string? LastError { get; private set; }
}

/// <summary>A consumer's record that it handled a message (design document 02, section 8.1).</summary>
/// <param name="consumer">The consumer.</param>
/// <param name="messageId">The message.</param>
/// <param name="processedAt">When.</param>
public sealed class InboxMessage(string consumer, string messageId, DateTimeOffset processedAt)
{
    /// <summary>The consumer.</summary>
    public string Consumer { get; private set; } = consumer;

    /// <summary>The message.</summary>
    public string MessageId { get; private set; } = messageId;

    /// <summary>When the consumer handled it.</summary>
    public DateTimeOffset ProcessedAt { get; private set; } = processedAt;
}

/// <summary>
/// The platform's own tables that every module's context maps: the outbox, which a module's save writes to.
/// Only the infrastructure context creates them in its migrations; the others exclude them from theirs.
/// </summary>
public static class PlatformTables
{
    /// <summary>The entity types a module's context may map although they are not the module's.</summary>
    public static readonly IReadOnlySet<Type> Types = new HashSet<Type> { typeof(OutboxMessage), typeof(InboxMessage) };

    /// <summary>The channel the outbox notifies when a save has written messages.</summary>
    public const string OutboxChannel = "prismrag_outbox";

    /// <summary>
    /// The outbox table. Its <c>workspace_id</c> routes a message to its consumers' workspace and is not an
    /// isolation boundary: only the dispatcher reads the table, across every workspace, so it has no row-level
    /// security.
    /// </summary>
    public const string OutboxTable = "outbox_messages";

    /// <summary>Maps the outbox, and for the owner also the inbox, which consumers write with SQL of their own.</summary>
    public static void Map(ModelBuilder modelBuilder, bool owner)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.Entity<OutboxMessage>(outbox =>
        {
            outbox.ToTable(OutboxTable, table =>
            {
                if (!owner)
                {
                    table.ExcludeFromMigrations();
                }
            });
            outbox.HasKey(message => message.Id);
            outbox.Property(message => message.Sequence).UseIdentityAlwaysColumn();
            outbox.Property(message => message.Kind).HasMaxLength(10);
            outbox.Property(message => message.Type).HasMaxLength(200);
            outbox.Property(message => message.Destination).HasMaxLength(200);
            outbox.Property(message => message.Payload).HasColumnType("jsonb");
            outbox.Property(message => message.TraceParent).HasMaxLength(100);
            outbox.Property(message => message.OrderingKey).HasMaxLength(300);
            outbox.HasIndex(message => new { message.NextAttemptAt, message.Sequence }).HasFilter("dispatched_at IS NULL AND dead_at IS NULL");
            outbox.HasIndex(message => new { message.OrderingKey, message.Sequence }).HasFilter("dispatched_at IS NULL AND dead_at IS NULL");
        });

        if (owner)
        {
            modelBuilder.Entity<InboxMessage>(inbox =>
            {
                inbox.ToTable("inbox_messages");
                inbox.HasKey(message => new { message.Consumer, message.MessageId });
                inbox.Property(message => message.Consumer).HasMaxLength(200);
                inbox.Property(message => message.MessageId).HasMaxLength(100);
            });
        }
    }
}

/// <summary>An integration event on its way to the outbox: its payload and the type name the payload declares.</summary>
/// <param name="Type">The event type.</param>
/// <param name="Payload">The payload.</param>
/// <param name="Workspace">
/// The workspace the event concerns, when it is not the aggregate's nor the current scope's: a workspace's own
/// events are published in that workspace, so that their consumers act in it.
/// </param>
public readonly record struct OutgoingEvent(string Type, object Payload, WorkspaceId? Workspace = null)
{
    /// <summary>The outgoing form of a payload, under the type name it declares, in the given workspace if any.</summary>
    public static OutgoingEvent Of<TEvent>(TEvent payload, WorkspaceId? workspace = null)
        where TEvent : IIntegrationEventPayload
    {
        ArgumentNullException.ThrowIfNull(payload);
        return new(TEvent.EventType, payload, workspace);
    }
}

/// <summary>Turns a module's domain events into the integration events other modules may know of.</summary>
public interface IIntegrationEventMapper
{
    /// <summary>The integration events a domain event becomes; none for an event that stays inside its module.</summary>
    IEnumerable<OutgoingEvent> Map(IDomainEvent domainEvent);
}

/// <summary>Schedules a job as part of a change: the job is queued only if the change is saved.</summary>
public interface IJobScheduler
{
    /// <summary>Adds the job to the outbox of the context; the next save writes it with the change.</summary>
    void Schedule(DbContext context, JobEnvelope job, EnqueueOptions? options = null);
}

/// <summary>The serialized form of a scheduled job.</summary>
/// <param name="Job">The job.</param>
/// <param name="Options">How to enqueue it.</param>
public sealed record ScheduledJob(JobEnvelope Job, EnqueueOptions? Options);

/// <summary>JSON for outbox payloads.</summary>
public static class OutboxJson
{
    /// <summary>The options: the web defaults, camel case.</summary>
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}

/// <summary>Writes jobs to the outbox.</summary>
/// <param name="timeProvider">Where the time and the ids come from.</param>
public sealed class JobScheduler(TimeProvider timeProvider) : IJobScheduler
{
    /// <inheritdoc />
    public void Schedule(DbContext context, JobEnvelope job, EnqueueOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(job);

        // The job continues the trace of the change that scheduled it.
        if (Activity.Current?.Id is { } trace && !job.Routing.ContainsKey(Jobs.JobRouting.TraceParent))
        {
            job = job with { Routing = new Dictionary<string, string>(job.Routing, StringComparer.Ordinal) { [Jobs.JobRouting.TraceParent] = trace } };
        }

        context.Add(new OutboxMessage(
            new IdFactory(timeProvider).NewGuid(),
            OutboxMessage.JobKind,
            job.JobType,
            job.Queue,
            JsonSerializer.Serialize(new ScheduledJob(job, options), OutboxJson.Options),
            job.Workspace,
            Activity.Current?.Id,
            "job:" + job.JobId,
            timeProvider.GetUtcNow()));
    }
}

/// <summary>
/// On every save, takes the domain events of the saved aggregates, maps them to integration events and adds one
/// outbox row per event to the same save (design document 02, section 8.1). After a save that wrote rows, it
/// notifies the outbox channel, so a dispatcher starts at once.
/// </summary>
/// <param name="mappers">The mappers of every module.</param>
/// <param name="timeProvider">Where the time and the ids come from.</param>
public sealed class OutboxInterceptor(IEnumerable<IIntegrationEventMapper> mappers, TimeProvider timeProvider) : SaveChangesInterceptor
{
    private readonly IIntegrationEventMapper[] _mappers = [.. mappers];
    private readonly ConditionalWeakTable<DbContext, object> _written = [];

    /// <inheritdoc />
    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Collect(eventData?.Context);
        return base.SavingChanges(eventData!, result);
    }

    /// <inheritdoc />
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Collect(eventData?.Context);
        return base.SavingChangesAsync(eventData!, result, cancellationToken);
    }

    /// <inheritdoc />
    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        if (eventData?.Context is { } context && Written(context))
        {
            context.Database.ExecuteSqlRaw(PostgresDialect.Instance.Notify("channel", "payload"), Notification());
        }

        return base.SavedChanges(eventData!, result);
    }

    /// <inheritdoc />
    public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        if (eventData?.Context is { } context && Written(context))
        {
            await context.Database.ExecuteSqlRawAsync(PostgresDialect.Instance.Notify("channel", "payload"), Notification(), cancellationToken).ConfigureAwait(false);
        }

        return await base.SavedChangesAsync(eventData!, result, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public override void SaveChangesFailed(DbContextErrorEventData eventData)
    {
        if (eventData?.Context is { } context)
        {
            _written.Remove(context);
        }

        base.SaveChangesFailed(eventData!);
    }

    private static object[] Notification() => [new Npgsql.NpgsqlParameter("channel", PlatformTables.OutboxChannel), new Npgsql.NpgsqlParameter("payload", string.Empty)];

    private bool Written(DbContext context) => _written.Remove(context);

    private void Collect(DbContext? context)
    {
        if (context is null || context.Model.FindEntityType(typeof(OutboxMessage)) is null)
        {
            return;
        }

        var trace = Activity.Current?.Id;
        var pending = new List<(OutgoingEvent Event, WorkspaceId? Workspace, string OrderingKey, DateTimeOffset OccurredAt)>();
        foreach (var entry in context.ChangeTracker.Entries<IHasDomainEvents>().ToList())
        {
            if (entry.Entity.DomainEvents.Count == 0)
            {
                continue;
            }

            var key = entry.Metadata.FindPrimaryKey()!.Properties.Select(property => entry.Property(property.Name).CurrentValue);
            var orderingKey = $"{entry.Metadata.ClrType.Name}:{string.Join(",", key)}";
            var workspace = (entry.Entity as IWorkspaceOwned)?.WorkspaceId ?? WorkspaceScope.CurrentWorkspace;
            foreach (var domainEvent in entry.Entity.TakeDomainEvents())
            {
                foreach (var outgoing in _mappers.SelectMany(mapper => mapper.Map(domainEvent)))
                {
                    var of = outgoing.Workspace ?? workspace;
                    pending.Add((outgoing, of is { IsEmpty: false } ? of : null, orderingKey, domainEvent.OccurredAt));
                }
            }
        }

        // EF Core inserts the rows of one table in key order, so the identity sequence follows the ids. Ids taken
        // in the same millisecond are not ordered among themselves; sorting them keeps the events in the order
        // they were raised.
        var factory = new IdFactory(timeProvider);
        var ids = pending.Select(_ => factory.NewGuid()).Order().ToArray();
        for (var i = 0; i < pending.Count; i++)
        {
            var (outgoing, workspace, orderingKey, occurredAt) = pending[i];
            context.Add(new OutboxMessage(
                ids[i],
                OutboxMessage.EventKind,
                outgoing.Type,
                destination: null,
                JsonSerializer.Serialize(outgoing.Payload, outgoing.Payload.GetType(), OutboxJson.Options),
                workspace,
                trace,
                orderingKey,
                occurredAt));
        }

        if (pending.Count > 0 || context.ChangeTracker.Entries<OutboxMessage>().Any(entry => entry.State == EntityState.Added))
        {
            _written.AddOrUpdate(context, context);
        }
    }
}
