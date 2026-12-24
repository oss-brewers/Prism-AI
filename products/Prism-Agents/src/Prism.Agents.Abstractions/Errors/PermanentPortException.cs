namespace Prism.Agents;

/// <summary>The request can never succeed as it is. A retry cannot succeed.</summary>
public sealed class PermanentPortException : PortException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed.</param>
    /// <param name="innerException">The underlying exception.</param>
    public PermanentPortException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    /// <inheritdoc />
    public override bool Retryable => false;
}
