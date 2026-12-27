using System.Diagnostics;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using PrismRag.Abstractions.Messaging;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Infrastructure.Messaging;

/// <summary>
/// The consumer's half of exactly-once effects (design document 02, section 8.1): before it acts on a message, a
/// consumer records that it has, in the transaction of its effect. A repeat finds the record and does nothing.
/// </summary>
public static class InboxGuard
{
    /// <summary>
    /// Records that the consumer handles the message. True the first time; false when the consumer has handled it
    /// already, and then the caller does nothing. It must run inside the transaction that saves the effect.
    /// </summary>
    /// <exception cref="InvalidOperationException">No transaction is open on the context.</exception>
    public static async Task<bool> TryBeginAsync(DbContext context, string consumer, string messageId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);
        ArgumentException.ThrowIfNullOrWhiteSpace(messageId);
        if (context.Database.CurrentTransaction is null)
        {
            throw new InvalidOperationException("The inbox record must be written in the transaction of the effect; begin one first.");
        }

        var written = await context.Database.ExecuteSqlAsync(
            $"INSERT INTO inbox_messages (consumer, message_id, processed_at) VALUES ({consumer}, {messageId}, {now}) ON CONFLICT DO NOTHING",
            cancellationToken).ConfigureAwait(false);
        return written == 1;
    }
}

/// <summary>What a handler knows about the integration event besides its payload.</summary>
/// <param name="MessageId">The event's id.</param>
/// <param name="OccurredAt">When it happened.</param>
/// <param name="Workspace">The workspace it happened in, which is also the scope the handler runs in.</param>
public sealed record IntegrationEventContext(string MessageId, DateTimeOffset OccurredAt, WorkspaceId? Workspace);

/// <summary>Reacts to an integration event of another module.</summary>
/// <typeparam name="TEvent">The event's payload.</typeparam>
public interface IIntegrationEventHandler<in TEvent>
    where TEvent : IIntegrationEventPayload
{
    /// <summary>
    /// Handles the event. Its changes, in the consumer's context, are saved with the inbox record. A failure is
    /// returned; the changes are then discarded and the bus delivers the event again.
    /// </summary>
    Task<Result> HandleAsync(TEvent integrationEvent, IntegrationEventContext context, CancellationToken cancellationToken);
}

/// <summary>One consumer's interest in one event type.</summary>
/// <param name="Consumer">The consumer, which is also the bus subscription: hosts with the same consumer share its events.</param>
/// <param name="EventType">The event type.</param>
/// <param name="ContextType">The consumer's context, whose transaction holds the effect and the inbox record.</param>
/// <param name="Invoke">Deserializes the payload and calls the handler from the scope.</param>
public sealed record EventSubscription(
    string Consumer,
    string EventType,
    Type ContextType,
    Func<IServiceProvider, IntegrationEvent, IntegrationEventContext, CancellationToken, Task<Result>> Invoke);

/// <summary>A handler's failure, thrown so that the bus delivers the event again.</summary>
public sealed class IntegrationEventHandlingException : Exception
{
    /// <summary>Creates the exception.</summary>
    public IntegrationEventHandlingException()
    {
    }

    /// <summary>Creates the exception.</summary>
    public IntegrationEventHandlingException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    public IntegrationEventHandlingException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Subscribes every consumer to the bus and hands each event to the consumer's handler for its type: in a scope of
/// its own, in the event's workspace, in the event's trace, and in one transaction with the inbox record.
/// </summary>
public sealed partial class EventSubscriptionHost : IHostedService
{
    /// <summary>The name of the source of the consumer activities, for listeners.</summary>
    public const string SourceName = "Prism.Rag.Messaging";

    /// <summary>The source of the consumer activities.</summary>
    public static readonly ActivitySource Source = new(SourceName);

    private readonly IEventBus _bus;
    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<EventSubscriptionHost> _logger;
    private readonly Dictionary<string, Dictionary<string, EventSubscription>> _consumers;
    private readonly List<IAsyncDisposable> _subscriptions = [];

    /// <summary>Creates the host.</summary>
    /// <exception cref="InvalidOperationException">A consumer has two handlers for one event type.</exception>
    public EventSubscriptionHost(IEventBus bus, IEnumerable<EventSubscription> subscriptions, IServiceScopeFactory scopes, TimeProvider timeProvider, ILogger<EventSubscriptionHost> logger)
    {
        ArgumentNullException.ThrowIfNull(subscriptions);
        _bus = bus;
        _scopes = scopes;
        _timeProvider = timeProvider;
        _logger = logger;
        _consumers = new(StringComparer.Ordinal);
        foreach (var subscription in subscriptions)
        {
            if (!_consumers.TryGetValue(subscription.Consumer, out var byType))
            {
                _consumers[subscription.Consumer] = byType = new(StringComparer.Ordinal);
            }

            if (!byType.TryAdd(subscription.EventType, subscription))
            {
                throw new InvalidOperationException($"The consumer '{subscription.Consumer}' has two handlers for '{subscription.EventType}'; a consumer has one handler per event type.");
            }
        }
    }

    /// <inheritdoc />
    public Task StartAsync(CancellationToken cancellationToken)
    {
        foreach (var (consumer, byType) in _consumers)
        {
            _subscriptions.Add(_bus.Subscribe(consumer, (integrationEvent, token) => DeliverAsync(consumer, byType, integrationEvent, token)));
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task StopAsync(CancellationToken cancellationToken)
    {
        foreach (var subscription in _subscriptions)
        {
            await subscription.DisposeAsync().ConfigureAwait(false);
        }

        _subscriptions.Clear();
    }

    private async Task DeliverAsync(string consumer, Dictionary<string, EventSubscription> byType, IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        if (!byType.TryGetValue(integrationEvent.Type, out var subscription))
        {
            return;
        }

        using var activity = Source.StartActivity($"consume {integrationEvent.Type}", ActivityKind.Consumer, integrationEvent.TraceParent);
        activity?.SetTag("messaging.consumer.group.name", consumer);
        activity?.SetTag("messaging.message.id", integrationEvent.Id);
        using var workspace = integrationEvent.Workspace is { IsEmpty: false } id ? WorkspaceScope.Begin(id) : null;

        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            var context = (DbContext)scope.ServiceProvider.GetRequiredService(subscription.ContextType);
            var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await using (transaction.ConfigureAwait(false))
            {
                if (!await InboxGuard.TryBeginAsync(context, consumer, integrationEvent.Id, _timeProvider.GetUtcNow(), cancellationToken).ConfigureAwait(false))
                {
                    LogRepeat(_logger, consumer, integrationEvent.Id);
                    return;
                }

                var result = await subscription.Invoke(
                    scope.ServiceProvider,
                    integrationEvent,
                    new IntegrationEventContext(integrationEvent.Id, integrationEvent.OccurredAt, integrationEvent.Workspace),
                    cancellationToken).ConfigureAwait(false);
                if (result.IsFailure)
                {
                    activity?.SetStatus(ActivityStatusCode.Error, result.Error.Code);
                    throw new IntegrationEventHandlingException($"The consumer '{consumer}' failed to handle {integrationEvent.Type} {integrationEvent.Id}: {result.Error.Code}.");
                }

                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    [LoggerMessage(EventId = 1, Level = LogLevel.Debug, Message = "The consumer {Consumer} has handled message {MessageId} already; the repeat is ignored")]
    private static partial void LogRepeat(ILogger logger, string consumer, string messageId);
}

/// <summary>Registers the outbox, its dispatcher, and the consumers of integration events.</summary>
public static class MessagingServiceCollectionExtensions
{
    /// <summary>
    /// Registers, when the host has a database, the outbox dispatcher and the subscription host (the outbox
    /// interceptor comes with persistence). The dispatcher needs the event bus and the job queue, the subscription
    /// host the bus; a host without them selected runs neither, and the plugin readiness check reports the
    /// missing provider.
    /// </summary>
    public static IServiceCollection AddPrismRagMessaging(this IServiceCollection services, OutboxOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        if (services.Any(descriptor => descriptor.ServiceType == typeof(OutboxOptions)))
        {
            return services;
        }

        services.AddSingleton(options ?? new OutboxOptions());

        // Audit records (L09, section 8): to the outbox where there is a database, straight to the sink where there is
        // none; the log is the sink unless the host registers its own.
        services.TryAddSingleton<PrismRag.Abstractions.Hosting.IKnowledgeAuditSink, LoggingAuditSink>();
        if (services.Any(descriptor => descriptor.ServiceType == typeof(Persistence.PersistenceOptions)))
        {
            services.TryAddSingleton<PrismRag.Abstractions.Hosting.IAuditRecorder, OutboxAuditRecorder>();
        }
        else
        {
            services.TryAddSingleton<PrismRag.Abstractions.Hosting.IAuditRecorder, DirectAuditRecorder>();
        }

        if (services.Any(descriptor => descriptor.ServiceType == typeof(Persistence.PersistenceOptions)))
        {
            services.AddSingleton<IHostedService>(provider => Selected<IEventBus>(provider) is { } bus && Selected<IJobQueue>(provider) is { } queue
                ? ActivatorUtilities.CreateInstance<OutboxDispatcher>(provider, bus, queue)
                : new Idle());
            services.AddSingleton<IHostedService>(provider => Selected<IEventBus>(provider) is { } bus
                ? ActivatorUtilities.CreateInstance<EventSubscriptionHost>(provider, bus)
                : new Idle());
        }

        return services;
    }

    /// <summary>
    /// Subscribes a consumer to an event type. The handler runs in a scope with the consumer's context, whose
    /// transaction holds both the handler's changes and the inbox record.
    /// </summary>
    /// <typeparam name="TEvent">The event's payload.</typeparam>
    /// <typeparam name="THandler">The handler.</typeparam>
    /// <typeparam name="TContext">The consumer's context.</typeparam>
    /// <param name="services">The services.</param>
    /// <param name="consumer">The consumer's name, stable across releases: the inbox records and the bus subscription carry it.</param>
    public static IServiceCollection AddIntegrationEventHandler<TEvent, THandler, TContext>(this IServiceCollection services, string consumer)
        where TEvent : IIntegrationEventPayload
        where THandler : class, IIntegrationEventHandler<TEvent>
        where TContext : DbContext
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(consumer);
        services.AddScoped<THandler>();
        services.AddSingleton(new EventSubscription(consumer, TEvent.EventType, typeof(TContext), async (provider, integrationEvent, context, cancellationToken) =>
        {
            var payload = JsonSerializer.Deserialize<TEvent>(integrationEvent.Payload, OutboxJson.Options)
                ?? throw new InvalidDataException($"Integration event {integrationEvent.Id} has no payload.");
            return await provider.GetRequiredService<THandler>().HandleAsync(payload, context, cancellationToken).ConfigureAwait(false);
        }));
        return services;
    }

    private static TPort? Selected<TPort>(IServiceProvider provider)
        where TPort : class
    {
        if (provider.GetService<Plugins.PortResolver<TPort>>() is { } resolver)
        {
            return resolver.TryResolve(out var port) ? port : null;
        }

        return provider.GetService<TPort>();
    }

    private sealed class Idle : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }
}
