namespace Prism.Agents;

/// <summary>The dependency did not answer in time. A retry can succeed.</summary>
public sealed class TimeoutPortException : PortException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The underlying exception.</param>
    public TimeoutPortException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    /// <inheritdoc />
    public override bool Retryable => true;
}
