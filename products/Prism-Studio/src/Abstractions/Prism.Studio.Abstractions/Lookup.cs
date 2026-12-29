namespace Prism.Studio;

/// <summary>How a lookup of something a document names ended (L04, section 8).</summary>
public enum LookupState
{
    /// <summary>It exists, and the caller may use it.</summary>
    Found = 0,

    /// <summary>It does not exist, or not in a form that can be used (a catalogue item without the version named).</summary>
    Missing = 1,

    /// <summary>It exists, and the caller may not use it.</summary>
    NotPermitted = 2,

    /// <summary>A design that exists and has no version yet.</summary>
    Unpublished = 3,
}

/// <summary>The outcome of a lookup: its state, and the value when it was found. Made with <see cref="Lookup"/>.</summary>
/// <typeparam name="T">What is looked up.</typeparam>
/// <param name="State">How the lookup ended.</param>
/// <param name="Value">The value; set exactly when <paramref name="State"/> is <see cref="LookupState.Found"/>.</param>
public sealed record Lookup<T>(LookupState State, T? Value)
    where T : class;

/// <summary>Makes the outcomes of a lookup.</summary>
public static class Lookup
{
    /// <summary>It was found.</summary>
    public static Lookup<T> Found<T>(T value)
        where T : class => new(LookupState.Found, value ?? throw new ArgumentNullException(nameof(value)));

    /// <summary>It does not exist.</summary>
    public static Lookup<T> Missing<T>()
        where T : class => new(LookupState.Missing, null);

    /// <summary>It exists, and the caller may not use it.</summary>
    public static Lookup<T> NotPermitted<T>()
        where T : class => new(LookupState.NotPermitted, null);

    /// <summary>A design without a version.</summary>
    public static Lookup<T> Unpublished<T>()
        where T : class => new(LookupState.Unpublished, null);
}
