using Prism.Agents.Internal;

namespace Prism.Agents.Sandbox;

/// <summary>What a sandbox provider says of itself (design 10, section 1; design 03, section 4): its id, the languages of its image, its
/// capabilities and the platforms it runs on. The core decides from the descriptor and the probe, never from the provider's type.</summary>
public sealed record SandboxProviderDescriptor
{
    private readonly IReadOnlyList<string> _languages = [];
    private readonly IReadOnlyList<string> _platforms = [];

    /// <summary>The provider's id, such as <c>container</c> or <c>remote</c>; what <c>Prism:Agents:Sandbox:Provider</c> names.</summary>
    public required string Id { get; init; }

    /// <summary>The languages its sandboxes run, such as <c>python</c> and <c>javascript</c>, in lower case.</summary>
    public IReadOnlyList<string> Languages { get => _languages; init => _languages = Frozen.List(value); }

    /// <summary>What it supports.</summary>
    public SandboxCapabilities Capabilities { get; init; }

    /// <summary>The platforms it runs on, such as <c>linux</c>; any when empty.</summary>
    public IReadOnlyList<string> Platforms { get => _platforms; init => _platforms = Frozen.List(value); }

    /// <summary>The level its configuration names, such as the level of a runtime it was told to use; null when it names none. Informational
    /// only: the runtime never takes it for the level, which is what <see cref="ISandboxProvider.ProbeIsolationAsync"/> measures (SBX-3).</summary>
    public SandboxIsolation? ConfiguredIsolation { get; init; }

    /// <summary>Where the provider sends code to run, when that is another machine: the executor's address of a remote provider, as scheme, host
    /// and port, with no path or credential; null for a provider that runs code on this machine. The audit record of an execution names it
    /// (design 10, section 13).</summary>
    public string? Endpoint { get; init; }

    /// <summary>Whether the provider runs a language, compared without regard to case.</summary>
    /// <param name="language">The language.</param>
    /// <returns>Whether it is among <see cref="Languages"/>.</returns>
    public bool Runs(string language) => Languages.Contains(language, StringComparer.OrdinalIgnoreCase);

    /// <inheritdoc />
    public bool Equals(SandboxProviderDescriptor? other) =>
        other is not null && string.Equals(Id, other.Id, StringComparison.Ordinal) && Capabilities == other.Capabilities && ConfiguredIsolation == other.ConfiguredIsolation
        && string.Equals(Endpoint, other.Endpoint, StringComparison.Ordinal)
        && Languages.SequenceEqual(other.Languages, StringComparer.Ordinal) && Platforms.SequenceEqual(other.Platforms, StringComparer.Ordinal);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Id, Capabilities, ConfiguredIsolation);
}
