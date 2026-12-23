namespace Prism.Agents;

/// <summary>A run was refused before it started: no tenant, a quota, a limit above its ceiling, an unknown agent (design 01, section 8).</summary>
public sealed class RunRefusedException : AgentException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="error">Why the run was refused.</param>
    /// <param name="innerException">The exception that caused it, if any.</param>
    public RunRefusedException(AgentError error, Exception? innerException = null)
        : base(error, innerException)
    {
    }
}
