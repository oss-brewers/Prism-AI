using System.Text.Json;

namespace Prism.Studio.Infrastructure.Messaging;

/// <summary>An integration event to deliver after the transaction that wrote it commits (L11, section 3: <c>outbox-dispatch</c>).</summary>
public sealed record OutboxMessage(Guid Id, string Type, JsonElement Payload, string? Workspace, DateTimeOffset OccurredAt)
{
    /// <summary>The trace context the delivery continues.</summary>
    public string? TraceParent { get; init; }
}

/// <summary>A handler of delivered integration events, by type. Delivery is at least once; <see cref="IInbox"/> makes a handler's effect once.</summary>
public interface IIntegrationEventHandler
{
    /// <summary>The types this handler takes, such as <c>studio.design.published</c>.</summary>
    IReadOnlyCollection<string> Types { get; }

    /// <summary>Handles one event.</summary>
    ValueTask HandleAsync(OutboxMessage message, CancellationToken ct);
}

/// <summary>What a consumer has processed: a message is processed once by each consumer, whatever the number of deliveries.</summary>
public interface IInbox
{
    /// <summary>Records that the consumer processed the message, and runs <paramref name="work"/> in the same transaction. False, without
    /// running the work, when the consumer had processed it before.</summary>
    ValueTask<bool> ProcessOnceAsync(string consumer, Guid messageId, Func<CancellationToken, ValueTask> work, CancellationToken ct);
}
