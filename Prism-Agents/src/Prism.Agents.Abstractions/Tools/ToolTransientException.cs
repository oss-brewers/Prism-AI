namespace Prism.Agents.Tools;

/// <summary>A tool's failure that may pass (design 06, section 4.2; TOOL-4): the tool pipeline retries the call when the tool may be retried,
/// a read-only tool by default or one whose <see cref="ToolDescriptor.Retry"/> says so, with backoff and a bounded count. When no attempt is
/// left, the model is told the message, as for any <see cref="ToolException"/>.</summary>
public class ToolTransientException : ToolException
{
    /// <summary>Creates the exception, with the code <c>tool.failed</c>.</summary>
    /// <param name="message">What the model is told when no attempt is left.</param>
    public ToolTransientException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">What the model is told when no attempt is left.</param>
    /// <param name="code">The tool's error code, recorded with the call.</param>
    /// <param name="innerException">The underlying exception, kept for the log only.</param>
    public ToolTransientException(string message, string code, Exception? innerException = null)
        : base(message, code, innerException)
    {
    }
}
