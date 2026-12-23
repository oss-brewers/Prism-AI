namespace Prism.Agents;

/// <summary>The dependency failed in a way that may pass. A retry can succeed.</summary>
public sealed class TransientPortException : PortException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The underlying exception.</param>
    public TransientPortException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    /// <inheritdoc />
    public override bool Retryable => true;
}
