namespace Prism.Agents;

/// <summary>The dependency refused the credential. A retry cannot succeed.</summary>
public sealed class AuthenticationPortException : PortException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed. It never carries the credential.</param>
    /// <param name="innerException">The underlying exception.</param>
    public AuthenticationPortException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }

    /// <inheritdoc />
    public override bool Retryable => false;
}
