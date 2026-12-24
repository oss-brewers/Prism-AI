namespace Prism.Agents.Hosting;

/// <summary>What happened to a run, as a lifecycle handler is told (design 08, section 3.6; STA-8).</summary>
public enum RunLifecycleKind
{
    /// <summary>The run started.</summary>
    Started,
    /// <summary>The run was suspended.</summary>
    Suspended,
    /// <summary>The run was resumed after a suspension.</summary>
    Resumed,
    /// <summary>The run completed.</summary>
    Completed,
    /// <summary>The run failed.</summary>
    Failed,
    /// <summary>The run was cancelled.</summary>
    Cancelled,
    /// <summary>The run waits for an approval.</summary>
    ApprovalRequested,
    /// <summary>An approval of the run was decided.</summary>
    ApprovalDecided,
}
