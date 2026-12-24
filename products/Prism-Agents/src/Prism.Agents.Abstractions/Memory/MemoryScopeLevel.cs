namespace Prism.Agents.Memory;

/// <summary>Whose memory a memory provider reads and writes (design 07, section 5; MEM-4). Every level is within one tenant.</summary>
public enum MemoryScopeLevel
{
    /// <summary>One user's memory with one agent: what the user said in any session with the agent. The default.</summary>
    User,

    /// <summary>One session's memory: what was said in this session only.</summary>
    Session,

    /// <summary>One agent's memory, shared by every user of the tenant.</summary>
    Agent,

    /// <summary>The tenant's memory, shared by every agent and user of the tenant.</summary>
    Tenant,
}
