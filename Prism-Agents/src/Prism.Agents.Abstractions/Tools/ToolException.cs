namespace Prism.Agents.Tools;

/// <summary>A tool's failure that the tool's author wrote for the model (design 06, section 4.3; TOOL-3): the tool pipeline gives the model this
/// message as the call's result, and records the call as failed with <see cref="Code"/>. Any other exception a tool throws reaches the model
/// as "the tool failed" with an identifier, and its message goes to the log alone, since it may name hosts, paths or keys.</summary>
public class ToolException : Exception
{
    /// <summary>Creates the exception, with the code <c>tool.failed</c>.</summary>
    /// <param name="message">What the model is told. It carries no secret and no internal detail.</param>
    public ToolException(string message)
        : this(message, AgentErrorCodes.ToolFailed, null)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What the model is told. It carries no secret and no internal detail.</param>
    /// <param name="code">The tool's error code, recorded with the call, such as <c>orders.not_found</c>.</param>
    /// <param name="innerException">The underlying exception, kept for the log only.</param>
    public ToolException(string message, string code, Exception? innerException = null)
        : base(message, innerException)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        Code = code;
    }

    /// <summary>The tool's error code, recorded with the call.</summary>
    public string Code { get; }
}
