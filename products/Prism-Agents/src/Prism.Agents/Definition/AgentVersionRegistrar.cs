namespace Prism.Agents.Definition;

/// <summary>Records each version of an agent the first time a process sees it, and moves its last-seen time forward after (design 02, section
/// 4.2; AGT-16). A version recorded with another configuration hash is a conflict, refused with <c>agent.version_conflict</c>.</summary>
internal sealed class AgentVersionRegistrar(IAgentVersionStore store, TimeProvider time)
{
    public async ValueTask<ConfigurationError?> RegisterAsync(AgentDescriptor agent, CancellationToken ct)
    {
        var now = time.GetUtcNow();
        var stored = await store.RecordAsync(new AgentVersionRecord
        {
            AgentName = agent.Name,
            Version = agent.Version,
            ConfigHash = agent.ConfigHash,
            Definition = AgentConfigurationHasher.CanonicalForm(agent.Definition),
            FirstSeenAt = now,
            LastSeenAt = now,
        }, ct);
        return string.Equals(stored.ConfigHash, agent.ConfigHash, StringComparison.Ordinal)
            ? null
            : new ConfigurationError(AgentErrorCodes.AgentVersionConflict, "Version",
                $"The version '{agent.Version}' of the agent '{agent.Name}' was first seen with the configuration hash {stored.ConfigHash[..12]}, and this definition has {agent.ConfigHash[..12]}.",
                "Give the changed definition a version of its own, or leave its version unset so that it is derived from the configuration hash.");
    }
}
