namespace Prism.Studio.Catalogue;

/// <summary>What a workspace's sandbox profiles reach together (L06, section 5): the least isolation among them and the widest of each limit, which
/// the projection gives Prism-Agents as the tenant's sandbox ceiling.</summary>
/// <param name="MinimumIsolation">The least isolation among the profiles.</param>
public sealed record SandboxCeiling(string MinimumIsolation)
{
    /// <summary>The most processors of a profile; null when a profile leaves it unlimited.</summary>
    public double? Processors { get; init; }

    /// <summary>The most memory of a profile, in bytes.</summary>
    public long? MemoryBytes { get; init; }

    /// <summary>The longest execution of a profile.</summary>
    public TimeSpan? WallClock { get; init; }

    /// <summary>The most output of a profile, in bytes.</summary>
    public long? OutputBytes { get; init; }

    /// <summary>Every destination a profile may reach, <c>host:port</c>.</summary>
    public IReadOnlyList<string> Destinations { get; init; } = [];
}

/// <summary>Reads a workspace's sandbox ceiling from its profiles; null when it has none.</summary>
public interface ISandboxCeilingReader
{
    /// <summary>The ceiling, read in the workspace named by the caller.</summary>
    ValueTask<SandboxCeiling?> ReadAsync(WorkspaceId workspace, CancellationToken ct);
}
