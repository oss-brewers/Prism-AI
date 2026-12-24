using System.Threading.Channels;

namespace Prism.Agents.PrismWorkflow;

/// <summary>The instances whose runs are to be projected (design 08, section 3.6): asked for by the observer and the sweep, taken by the
/// projection service. An instance asked for twice before it is taken is projected once.</summary>
internal sealed class RunProjectionQueue
{
    private readonly Channel<string> _channel = Channel.CreateUnbounded<string>(new UnboundedChannelOptions { SingleReader = true });
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, byte> _queued = new(StringComparer.Ordinal);

    public void Request(string instanceId)
    {
        if (_queued.TryAdd(instanceId, 0))
        {
            _channel.Writer.TryWrite(instanceId);
        }
    }

    public async ValueTask<string> TakeAsync(CancellationToken ct)
    {
        var instance = await _channel.Reader.ReadAsync(ct);
        _queued.TryRemove(instance, out _);
        return instance;
    }
}
