namespace Prism.Agents.Storage.InMemory;

/// <summary>The record of the versions of agents that were seen, in memory (design 02, section 4.2). Shared by every tenant.</summary>
public sealed class InMemoryAgentVersionStore : IAgentVersionStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<(string Agent, string Version), AgentVersionRecord> _versions = [];

    /// <inheritdoc />
    public ValueTask<AgentVersionRecord> RecordAsync(AgentVersionRecord version, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(version);
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            var key = (version.AgentName, version.Version);
            var stored = _versions.TryGetValue(key, out var existing)
                ? existing with { LastSeenAt = version.LastSeenAt > existing.LastSeenAt ? version.LastSeenAt : existing.LastSeenAt }
                : version with { Definition = version.Definition.Clone() };
            _versions[key] = stored;
            return ValueTask.FromResult(stored);
        }
    }

    /// <inheritdoc />
    public ValueTask<AgentVersionRecord?> GetAsync(string agentName, string version, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return ValueTask.FromResult(_versions.GetValueOrDefault((agentName, version)));
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<AgentVersionRecord>> ListAsync(string agentName, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        lock (_gate)
        {
            return ValueTask.FromResult<IReadOnlyList<AgentVersionRecord>>(
                [.. _versions.Values.Where(v => string.Equals(v.AgentName, agentName, StringComparison.Ordinal)).OrderBy(v => v.FirstSeenAt)]);
        }
    }
}
