namespace Prism.Agents;

/// <summary>An operation of Prism-Agents was refused or failed (design 01, section 8). It carries the <see cref="AgentError"/>, whose code
/// is stable. A run that ends is not an exception: its result carries the error.</summary>
public class AgentException : Exception
{
    /// <summary>Creates the exception.</summary>
    /// <param name="error">The error.</param>
    /// <param name="innerException">The exception that caused it, if any.</param>
    public AgentException(AgentError error, Exception? innerException = null)
        : base((error ?? throw new ArgumentNullException(nameof(error))).Message, innerException)
    {
        Error = error;
    }

    /// <summary>The error, with its stable code.</summary>
    public AgentError Error { get; }
}
