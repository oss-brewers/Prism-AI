using System.Text.Json;

namespace Prism.Agents;

/// <summary>That a version of an agent was seen, with the hash of its configuration (design 02, section 4.2; AGT-16). Not tenant-owned.</summary>
public sealed record AgentVersionRecord
{
    /// <summary>The agent's name.</summary>
    public required string AgentName { get; init; }

    /// <summary>The version.</summary>
    public required string Version { get; init; }

    /// <summary>The hash of the configuration the version was first seen with.</summary>
    public required string ConfigHash { get; init; }

    /// <summary>The canonical form that the hash covers, so that what a model was sent can be reconstructed after the code changed (OBS-6).</summary>
    public required JsonElement Definition { get; init; }

    /// <summary>When the version was first seen.</summary>
    public required DateTimeOffset FirstSeenAt { get; init; }

    /// <summary>When a process last registered the version.</summary>
    public required DateTimeOffset LastSeenAt { get; init; }
}
