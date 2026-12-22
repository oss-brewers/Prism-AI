namespace PrismRag.SharedKernel.Ids;

/// <summary>
/// Creates time-ordered identifiers (UUID version 7). This is the only place in the solution that creates
/// a GUID; <c>Guid.NewGuid</c> is banned everywhere else, so that every id sorts by creation time and
/// tests can control the time an id carries.
/// </summary>
public sealed class IdFactory(TimeProvider timeProvider)
{
    /// <summary>The factory that reads the system clock.</summary>
    public static IdFactory System { get; } = new(TimeProvider.System);

    /// <summary>A new identifier whose leading 48 bits are the current time in milliseconds.</summary>
    public Guid NewGuid() => Guid.CreateVersion7(timeProvider.GetUtcNow());
}
