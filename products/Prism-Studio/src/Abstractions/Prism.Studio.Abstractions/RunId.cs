namespace Prism.Studio;

/// <summary>A run: the suite's run identifier, opaque and time-ordered (L01, section 1). Studio makes it before starting a run, and gives the
/// same value to the component as its run identifier or idempotency key (L07, section 1).</summary>
public readonly record struct RunId
{
    /// <summary>Wraps a run identifier.</summary>
    /// <exception cref="ArgumentException">The value is empty or longer than 128 characters.</exception>
    public RunId(string value)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value.Length, 128, nameof(value));
        Value = value;
    }

    /// <summary>The identifier.</summary>
    public string Value { get; }

    /// <summary>A new run identifier: <c>run_</c> and a time-ordered GUID, so that identifiers sort by when they were made.</summary>
    public static RunId New(TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(time);
        return new RunId("run_" + Guid.CreateVersion7(time.GetUtcNow()).ToString("N"));
    }

    /// <inheritdoc />
    public override string ToString() => Value ?? string.Empty;
}
