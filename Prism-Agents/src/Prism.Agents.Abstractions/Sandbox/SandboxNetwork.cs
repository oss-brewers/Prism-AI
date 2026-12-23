using Prism.Agents.Internal;

namespace Prism.Agents.Sandbox;

/// <summary>The network of one sandbox (design 10, section 5; SBX-5): none by default, or a list of destinations within the deployment's own.
/// Equal by value.</summary>
public sealed record SandboxNetwork
{
    private readonly IReadOnlyList<SandboxDestination> _destinations = [];

    /// <summary>No network interface but the sandbox's own loopback.</summary>
    public static SandboxNetwork None { get; } = new();

    /// <summary>The destinations the sandbox may reach; none when empty.</summary>
    public IReadOnlyList<SandboxDestination> Destinations { get => _destinations; init => _destinations = Frozen.List(value); }

    /// <summary>Whether the sandbox has no network.</summary>
    public bool IsClosed => Destinations.Count == 0;

    /// <inheritdoc />
    public bool Equals(SandboxNetwork? other) => other is not null && Destinations.SequenceEqual(other.Destinations);

    /// <inheritdoc />
    public override int GetHashCode() => Destinations.Count;
}
