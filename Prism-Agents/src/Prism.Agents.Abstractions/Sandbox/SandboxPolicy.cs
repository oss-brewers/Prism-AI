using Prism.Agents.Internal;

namespace Prism.Agents.Sandbox;

/// <summary>A tenant's or an agent's sandbox policy, over the deployment's (design 10, sections 2, 4 and 5; design 09, section 2). Each member
/// may only tighten what is above it: a minimum isolation level that is higher, limits that are lower, network destinations that are among
/// the deployment's. A member left null takes the value above. Equal by value.</summary>
public sealed record SandboxPolicy
{
    private readonly IReadOnlyList<SandboxDestination>? _networkDestinations;

    /// <summary>The minimum isolation level; the level above when null.</summary>
    public SandboxIsolation? MinimumIsolation { get; init; }

    /// <summary>The limits of one execution; the limits above when null.</summary>
    public SandboxLimits? Limits { get; init; }

    /// <summary>The destinations a sandbox may reach, each among the deployment's; the list above when null, none when empty.</summary>
    public IReadOnlyList<SandboxDestination>? NetworkDestinations
    {
        get => _networkDestinations;
        init => _networkDestinations = value is null ? null : Frozen.List(value);
    }

    /// <inheritdoc />
    public bool Equals(SandboxPolicy? other) =>
        other is not null && MinimumIsolation == other.MinimumIsolation && Equals(Limits, other.Limits)
        && (NetworkDestinations is null ? other.NetworkDestinations is null : other.NetworkDestinations is not null && NetworkDestinations.SequenceEqual(other.NetworkDestinations));

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(MinimumIsolation, Limits, NetworkDestinations?.Count);
}
