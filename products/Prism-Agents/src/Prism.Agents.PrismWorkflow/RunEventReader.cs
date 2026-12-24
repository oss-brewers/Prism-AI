using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Storage;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;

namespace Prism.Agents.PrismWorkflow;

/// <summary>Reads a run's events from its instance (design 08, section 3.6): Prism AI Workflow's own stream's pattern. To follow, it subscribes
/// to the live bus first, then reads the store from the start, and then reads the store again whenever the bus delivers a stored event it has not
/// read, or a short while passes; a text delta, which is never stored, is passed through as it arrives. Each stored event is mapped in the
/// instance's order, so that a reader that reconnects with its last sequence misses nothing and sees nothing twice. Following ends with the run's
/// last event, or when the instance is terminal and nothing more is stored.</summary>
internal sealed class RunEventReader(IServiceProvider services, string instanceId, string tenant, RunRecord run)
{
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(250);

    public async IAsyncEnumerable<RunHostEvent> ReadAsync(long afterSequence, bool follow, [EnumeratorCancellation] CancellationToken ct)
    {
        var store = services.GetRequiredService<IEventStore>();
        var mapper = new PrismWorkflowEventMapper(run);
        Channel<EventEnvelope>? live = null;
        using var subscription = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task? pump = null;
        if (follow && services.GetService<INotificationBus>() is { } bus)
        {
            live = Channel.CreateUnbounded<EventEnvelope>(new UnboundedChannelOptions { SingleReader = true });
            pump = PumpAsync(bus, live.Writer, subscription.Token);
        }

        try
        {
            while (true)
            {
                foreach (var e in await ReadStoredAsync(store, mapper, afterSequence, ct))
                {
                    yield return e;
                }

                if (!follow || mapper.Ended || await TerminalAndReadAsync(store, mapper, ct))
                {
                    yield break;
                }

                foreach (var delta in await WaitAsync(live, mapper, ct))
                {
                    yield return delta;
                }
            }
        }
        finally
        {
            await subscription.CancelAsync();
            if (pump is not null)
            {
                await pump.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            }
        }
    }

    private async Task<List<RunHostEvent>> ReadStoredAsync(IEventStore store, PrismWorkflowEventMapper mapper, long afterSequence, CancellationToken ct)
    {
        using var scope = TenantScope.Begin(tenant);
        var batch = new List<RunHostEvent>();
        await foreach (var e in store.ReadAsync(instanceId, mapper.InstanceSequence, ct))
        {
            if (mapper.Map(e) is { } mapped && mapped.Sequence > afterSequence)
            {
                batch.Add(mapped);
            }
        }

        return batch;
    }

    // Waits for the bus to say that something was stored, or for the poll; the deltas it delivers meanwhile are returned at once.
    private static async Task<List<RunHostEvent>> WaitAsync(Channel<EventEnvelope>? live, PrismWorkflowEventMapper mapper, CancellationToken ct)
    {
        var deltas = new List<RunHostEvent>();
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(ct);
        wait.CancelAfter(Poll);
        try
        {
            while (live is not null && await live.Reader.WaitToReadAsync(wait.Token))
            {
                var stored = false;
                while (live.Reader.TryRead(out var envelope))
                {
                    if (envelope.IsStreamOnly)
                    {
                        if (mapper.MapTransient(envelope) is { } delta)
                        {
                            deltas.Add(delta);
                        }
                    }
                    else if (envelope.Sequence > mapper.InstanceSequence)
                    {
                        stored = true;
                    }
                }

                if (stored || deltas.Count > 0)
                {
                    return deltas;
                }
            }

            await Task.Delay(Poll, wait.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            // The poll: the store is read again.
        }

        return deltas;
    }

    private async Task<bool> TerminalAndReadAsync(IEventStore store, PrismWorkflowEventMapper mapper, CancellationToken ct)
    {
        using var scope = TenantScope.Begin(tenant);
        var instance = await services.GetRequiredService<IInstanceStore>().GetAsync(instanceId, ct);
        return instance is null || (instance.Status.IsTerminal() && await store.MaxSequenceAsync(instanceId, ct) <= mapper.InstanceSequence);
    }

    private async Task PumpAsync(INotificationBus bus, ChannelWriter<EventEnvelope> writer, CancellationToken ct)
    {
        try
        {
            await foreach (var envelope in bus.SubscribeAsync(instanceId, ct))
            {
                await writer.WriteAsync(envelope, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // The reader stopped.
        }
        finally
        {
            writer.TryComplete();
        }
    }
}
