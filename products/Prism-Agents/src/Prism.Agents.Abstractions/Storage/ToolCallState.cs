namespace Prism.Agents.Storage;

/// <summary>Where a call is in the journal (design 02, section 4.5).</summary>
public enum ToolCallState
{
    /// <summary>Recorded with its verdict (T1), not started.</summary>
    Proposed,

    /// <summary>About to execute or executing (T3); the attempt is counted.</summary>
    Started,

    /// <summary>Returned a result (T4).</summary>
    Completed,

    /// <summary>Failed (T4); the result says how.</summary>
    Failed,

    /// <summary>Refused by screening.</summary>
    Denied,

    /// <summary>Rejected by a person, or its approval expired.</summary>
    Rejected,
}
