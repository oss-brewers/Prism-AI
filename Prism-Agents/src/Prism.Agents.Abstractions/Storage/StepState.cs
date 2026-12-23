namespace Prism.Agents.Storage;

/// <summary>Where a step is in the journal (design 02, section 4.5).</summary>
public enum StepState
{
    /// <summary>The model's response is recorded (T1); the step is not committed.</summary>
    Responded,

    /// <summary>The step is committed (T5).</summary>
    Committed,
}
