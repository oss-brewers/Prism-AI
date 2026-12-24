namespace PrismRag.SharedKernel;

/// <summary>An <see cref="IClock"/> over a <see cref="TimeProvider"/>: the system's in production, a fake one in tests.</summary>
public sealed class SystemClock(TimeProvider timeProvider) : IClock
{
    /// <inheritdoc />
    public DateTimeOffset UtcNow => timeProvider.GetUtcNow();
}
