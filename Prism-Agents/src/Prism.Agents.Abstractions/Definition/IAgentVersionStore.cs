namespace Prism.Agents;

/// <summary>The record of the versions of agents that were seen (design 02, section 4.2; AGT-16). The one store of Prism-Agents that is not
/// tenant-owned, which is why it is not among the tenant-scoped interfaces of <c>Prism.Agents.Storage</c>.</summary>
public interface IAgentVersionStore
{
    /// <summary>Records that a version was seen: inserts it when it is new, and otherwise moves its <see cref="AgentVersionRecord.LastSeenAt"/>
    /// forward and keeps the rest.</summary>
    /// <param name="version">The version as this process sees it.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The record as stored. A <see cref="AgentVersionRecord.ConfigHash"/> that differs from the one given is a conflict.</returns>
    ValueTask<AgentVersionRecord> RecordAsync(AgentVersionRecord version, CancellationToken ct);

    /// <summary>Reads a version.</summary>
    /// <param name="agentName">The agent's name.</param>
    /// <param name="version">The version.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The record, or null.</returns>
    ValueTask<AgentVersionRecord?> GetAsync(string agentName, string version, CancellationToken ct);

    /// <summary>Lists the versions of an agent, the first seen first.</summary>
    /// <param name="agentName">The agent's name.</param>
    /// <param name="ct">Cancels the read.</param>
    /// <returns>The records.</returns>
    ValueTask<IReadOnlyList<AgentVersionRecord>> ListAsync(string agentName, CancellationToken ct);
}
