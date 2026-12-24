using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Prism.Agents.Internal;

namespace Prism.Agents;

/// <summary>Where the context of an agent's steps comes from, and how its history is kept within the model's window (design 04, section 2;
/// design 07): the framework's context providers, each with the options it is asked under, and the context strategy. A provider and a strategy
/// are code: two options are equal when they name providers of the same types in the same order with equal options, and strategies of the same
/// type that are equal (design 04, section 2.1).</summary>
public sealed record ContextOptions
{
    private readonly IReadOnlyList<ContextProviderRegistration> _registrations = [];

    /// <summary>The context providers, asked in order, with the default options.</summary>
    public IReadOnlyList<AIContextProvider> Providers
    {
        get => [.. _registrations.Select(r => r.Provider)];
        init => _registrations = Frozen.List((value ?? throw new ArgumentNullException(nameof(value))).Select(p => new ContextProviderRegistration(p)));
    }

    /// <summary>The context providers, asked in order, each with its options.</summary>
    public IReadOnlyList<ContextProviderRegistration> Registrations { get => _registrations; init => _registrations = Frozen.List(value); }

    /// <summary>The strategy that keeps the history within the model's window (design 07, section 3; MEM-2): any <see cref="IChatReducer"/>, such
    /// as one of <c>ContextStrategies</c>. When null, the runtime's default: <c>ContextStrategies.Automatic()</c> for an agent with tools, and
    /// <c>ContextStrategies.None</c> for one without.</summary>
    public IChatReducer? Strategy { get; init; }

    /// <inheritdoc />
    public bool Equals(ContextOptions? other) =>
        other is not null && Registrations.SequenceEqual(other.Registrations) && SameStrategy(Strategy, other.Strategy);

    /// <inheritdoc />
    public override int GetHashCode() => Registrations.Count;

    // Strategies of one type that are equal: the built-in ones by value, a host's own as its type defines equality.
    private static bool SameStrategy(IChatReducer? a, IChatReducer? b) =>
        a is null ? b is null : b is not null && a.GetType() == b.GetType() && a.Equals(b);
}
