using System.Collections.Concurrent;

namespace Prism.Agents.PrismWorkflow;

/// <summary>The operator's suspensions of runs that this process holds in a step (design 08, section 3.5): the step in flight finishes, and the
/// turn suspends its own instance before it advances another. A run held elsewhere, or parked, is suspended through Prism AI Workflow directly.</summary>
internal sealed class SuspendRequests
{
    private readonly ConcurrentDictionary<string, string?> _requested = new(StringComparer.Ordinal);

    public void Request(string instanceId, string? reason) => _requested[instanceId] = reason;

    public bool IsRequested(string instanceId) => _requested.ContainsKey(instanceId);

    public bool TryTake(string instanceId, out string? reason) => _requested.TryRemove(instanceId, out reason);

    public bool Cancel(string instanceId) => _requested.TryRemove(instanceId, out _);
}
