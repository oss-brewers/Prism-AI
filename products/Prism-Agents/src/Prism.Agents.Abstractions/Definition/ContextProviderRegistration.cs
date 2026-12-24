using Microsoft.Agents.AI;

namespace Prism.Agents;

/// <summary>A context provider of an agent with the options it is asked under (design 07, section 4).</summary>
/// <param name="Provider">The provider: any framework <see cref="AIContextProvider"/>.</param>
/// <param name="Options">How it is asked.</param>
public sealed record ContextProviderRegistration(AIContextProvider Provider, ContextProviderOptions Options)
{
    /// <summary>A provider with the default options.</summary>
    /// <param name="provider">The provider.</param>
    public ContextProviderRegistration(AIContextProvider provider)
        : this(provider, ContextProviderOptions.Default)
    {
    }

    /// <inheritdoc />
    /// <remarks>A provider is code: two registrations are equal when their providers are of one type and their options are equal.</remarks>
    public bool Equals(ContextProviderRegistration? other) =>
        other is not null && Provider?.GetType() == other.Provider?.GetType() && Equals(Options, other.Options);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Provider?.GetType(), Options);
}
