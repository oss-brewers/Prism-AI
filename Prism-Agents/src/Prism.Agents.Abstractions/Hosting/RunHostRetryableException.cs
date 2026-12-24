namespace Prism.Agents.Hosting;

/// <summary>A step failed for a reason that a later attempt may not meet, such as a store of Prism-Agents that could not be reached (design 08,
/// section 3.7; STA-15). A run host retries the segment from its last checkpoint, up to its maximum of attempts, and never inside the step: the
/// step's own retries are the model gateway's and the tool pipeline's. A step that is advanced again replays what its journal holds.</summary>
public sealed class RunHostRetryableException : AgentException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="error">What failed.</param>
    /// <param name="innerException">The exception that caused it, if any.</param>
    public RunHostRetryableException(AgentError error, Exception? innerException = null)
        : base(error, innerException)
    {
    }
}
