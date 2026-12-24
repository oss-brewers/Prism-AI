namespace Prism.Agents.Runs;

/// <summary>The status of a run (design 04, section 4, figure 1; AGT-12). The run host is the authority; the run record is its projection.</summary>
public enum RunStatus
{
    /// <summary>Admitted and not yet started by the run host.</summary>
    Pending,

    /// <summary>A step is executing, or the next one is due.</summary>
    Running,

    /// <summary>Parked until a decision on a tool call arrives.</summary>
    WaitingForApproval,

    /// <summary>Parked until the user answers a question.</summary>
    WaitingForInput,

    /// <summary>Suspended by an operator, a tenant's suspension or the host's shutdown.</summary>
    Suspended,

    /// <summary>Ended with a final answer.</summary>
    Completed,

    /// <summary>Ended without an answer; the end reason says why.</summary>
    Failed,

    /// <summary>Ended by cancellation.</summary>
    Cancelled,
}
