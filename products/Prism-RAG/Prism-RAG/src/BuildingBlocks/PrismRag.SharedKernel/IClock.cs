namespace PrismRag.SharedKernel;

/// <summary>
/// The current time, for domain code. Domain code asks this instead of the system clock so that tests can
/// decide what time it is.
/// </summary>
public interface IClock
{
    /// <summary>The current instant in UTC.</summary>
    DateTimeOffset UtcNow { get; }
}
