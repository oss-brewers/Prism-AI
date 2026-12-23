namespace Prism.Agents.Storage;

/// <summary>What the journal holds for a step, with the run's counters (design 04, section 5.3).</summary>
/// <param name="Run">The run; null when the tenant has no such run.</param>
/// <param name="Step">The step; null when nothing is recorded for it.</param>
public sealed record StepJournalView(RunRecord? Run, StepRecord? Step);
