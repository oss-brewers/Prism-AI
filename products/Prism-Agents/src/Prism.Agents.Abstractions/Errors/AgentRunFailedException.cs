namespace Prism.Agents;

/// <summary>A run that the caller waited for ended in failure, where the operation's contract is to throw rather than to return the
/// result (design 01, section 8).</summary>
public sealed class AgentRunFailedException : AgentException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="run">The run that failed.</param>
    /// <param name="error">Why it failed.</param>
    /// <param name="innerException">The exception that caused it, if any.</param>
    public AgentRunFailedException(RunId run, AgentError error, Exception? innerException = null)
        : base(error, innerException)
    {
        Run = run;
    }

    /// <summary>The run that failed.</summary>
    public RunId Run { get; }
}
