namespace Prism.Agents.Contexts;

/// <summary>The key of each context provider of an agent in the journal (design 07, section 4): the key its options give, or its type's name,
/// with <c>#2</c>, <c>#3</c> and so on after the name for a second and later provider of the same type.</summary>
internal static class ContextProviderKeys
{
    /// <summary>The longest key.</summary>
    public const int MaxLength = 128;

    /// <summary>The keys of the registrations, in order.</summary>
    /// <param name="registrations">The registrations.</param>
    /// <returns>The keys.</returns>
    public static IReadOnlyList<string> Of(IReadOnlyList<ContextProviderRegistration> registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        var seen = new Dictionary<string, int>(StringComparer.Ordinal);
        var keys = new List<string>(registrations.Count);
        foreach (var registration in registrations)
        {
            if (registration.Options.Key is { } key)
            {
                keys.Add(key);
                continue;
            }

            var name = registration.Provider.GetType().Name;
            seen[name] = seen.GetValueOrDefault(name) + 1;
            keys.Add(seen[name] == 1 ? name : $"{name}#{seen[name]}");
        }

        return keys;
    }
}
