using Microsoft.Agents.AI;
using Prism.Agents.Internal;

namespace Prism.Agents;

/// <summary>Where the context of an agent's steps comes from (design 04, section 2; design 07): the framework's context providers. A provider
/// is code: two options are equal when they name providers of the same types in the same order (design 04, section 2.1).</summary>
public sealed record ContextOptions
{
    private readonly IReadOnlyList<AIContextProvider> _providers = [];

    /// <summary>The context providers, asked in order.</summary>
    public IReadOnlyList<AIContextProvider> Providers { get => _providers; init => _providers = Frozen.List(value); }

    /// <inheritdoc />
    public bool Equals(ContextOptions? other) =>
        other is not null && Providers.Select(p => p.GetType()).SequenceEqual(other.Providers.Select(p => p.GetType()));

    /// <inheritdoc />
    public override int GetHashCode() => Providers.Count;
}
