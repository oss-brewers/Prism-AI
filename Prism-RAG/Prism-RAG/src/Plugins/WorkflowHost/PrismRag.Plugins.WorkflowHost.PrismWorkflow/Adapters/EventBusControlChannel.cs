using System.Collections.Concurrent;
using System.Text.Json;
using Prism.Workflows.Abstractions;
using PrismRag.Abstractions.Messaging;

namespace PrismRag.Plugins.WorkflowHost.PrismWorkflow.Adapters;

/// <summary>
/// Prism Workflow's control signals — stop running this instance — between replicas over the platform's event bus. Every
/// replica subscribes under a name of its own, so every one hears every signal and acts on those for the instances it
/// runs. A signal is an optimisation: the instance's row is the authority, and a replica that misses one finds the same
/// when its lease next renews.
/// </summary>
public sealed class EventBusControlChannel : IControlChannel, IAsyncDisposable
{
    /// <summary>The type of the integration events that carry the signals.</summary>
    public const string EventType = "workflowhost.prismworkflow.control";

    private readonly IEventBus _bus;
    private readonly TimeProvider _clock;
    private readonly ConcurrentDictionary<string, ConcurrentDictionary<Guid, Func<ControlSignal, Task>>> _handlers = new(StringComparer.Ordinal);
    private readonly IAsyncDisposable _subscription;

    /// <summary>Subscribes the replica to the signals.</summary>
    /// <param name="bus">The platform's event bus.</param>
    /// <param name="replica">The replica's name, which makes its subscription its own.</param>
    /// <param name="clock">The clock of the signals' ids.</param>
    public EventBusControlChannel(IEventBus bus, string replica, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(bus);
        ArgumentException.ThrowIfNullOrWhiteSpace(replica);
        _bus = bus;
        _clock = clock ?? TimeProvider.System;
        _subscription = bus.Subscribe($"{EventType}.{replica}", OnEventAsync);
    }

    /// <inheritdoc />
    public async ValueTask PublishAsync(ControlSignal signal, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(signal);
        await _bus.PublishAsync(new IntegrationEvent
        {
            Id = $"{signal.InstanceId}:{signal.Action}:{_clock.GetUtcNow().ToUnixTimeMilliseconds()}",
            Type = EventType,
            OccurredAt = signal.At,
            Payload = JsonSerializer.Serialize(signal),
        }, cancellationToken).ConfigureAwait(false);
    }

    /// <inheritdoc />
    public Task<IAsyncDisposable> SubscribeAsync(string instanceId, Func<ControlSignal, Task> handler, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instanceId);
        ArgumentNullException.ThrowIfNull(handler);
        var key = Guid.CreateVersion7(_clock.GetUtcNow());
        var handlers = _handlers.GetOrAdd(instanceId, _ => new ConcurrentDictionary<Guid, Func<ControlSignal, Task>>());
        handlers[key] = handler;
        return Task.FromResult<IAsyncDisposable>(new Registration(() =>
        {
            handlers.TryRemove(key, out _);
            if (handlers.IsEmpty)
            {
                _handlers.TryRemove(KeyValuePair.Create(instanceId, handlers));
            }
        }));
    }

    /// <inheritdoc />
    public ValueTask DisposeAsync() => _subscription.DisposeAsync();

    private async Task OnEventAsync(IntegrationEvent integrationEvent, CancellationToken cancellationToken)
    {
        if (integrationEvent.Type != EventType || JsonSerializer.Deserialize<ControlSignal>(integrationEvent.Payload) is not { } signal
            || !_handlers.TryGetValue(signal.InstanceId, out var handlers))
        {
            return;
        }

        foreach (var handler in handlers.Values)
        {
            await handler(signal).ConfigureAwait(false);
        }
    }

    private sealed class Registration(Action remove) : IAsyncDisposable
    {
        public ValueTask DisposeAsync()
        {
            remove();
            return ValueTask.CompletedTask;
        }
    }
}
