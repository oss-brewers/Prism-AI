namespace Prism.Agents.Storage;

/// <summary>What a step commit found (design 02, section 6; STO-5).</summary>
public enum StepCommitResult
{
    /// <summary>The commit was applied.</summary>
    Committed,

    /// <summary>The same writer had already committed the step; nothing changed. The stepper moves on.</summary>
    AlreadyCommitted,

    /// <summary>Another writer committed the step; nothing changed. The segment stops without side effects.</summary>
    Superseded,
}
