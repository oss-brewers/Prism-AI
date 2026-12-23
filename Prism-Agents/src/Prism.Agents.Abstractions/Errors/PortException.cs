namespace Prism.Agents;

/// <summary>What an adapter throws when its dependency fails (design 01, section 8; design 03, section 4). The type says whether a retry
/// can succeed. The component that called the adapter maps it to an <see cref="AgentError"/> with <see cref="PortErrorMapper"/>.</summary>
public abstract class PortException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What failed. It carries no secret and no content.</param>
    /// <param name="innerException">The driver's or the SDK's exception, kept for the log only.</param>
    protected PortException(string message, Exception? innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Whether a retry of the same request can succeed.</summary>
    public abstract bool Retryable { get; }
}
