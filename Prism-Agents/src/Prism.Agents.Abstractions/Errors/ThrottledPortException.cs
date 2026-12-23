namespace Prism.Agents;

/// <summary>The dependency refused for load, and may say when to return. A retry can succeed after the delay.</summary>
public sealed class ThrottledPortException : PortException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="retryAfter">When to return, where the dependency said.</param>
    /// <param name="innerException">The underlying exception.</param>
    public ThrottledPortException(string message, TimeSpan? retryAfter = null, Exception? innerException = null)
        : base(message, innerException)
    {
        RetryAfter = retryAfter;
    }

    /// <summary>When to return, where the dependency said.</summary>
    public TimeSpan? RetryAfter { get; }

    /// <inheritdoc />
    public override bool Retryable => true;
}
