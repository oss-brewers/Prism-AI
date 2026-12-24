namespace Prism.Agents.Storage;

/// <summary>The result of creating a run (design 02, section 3).</summary>
/// <param name="Outcome">What happened.</param>
/// <param name="Run">The run created, or the one that existed; for <see cref="RunAdmissionOutcome.SessionBusy"/>, the run that holds the session;
/// null when nothing was created and none existed.</param>
/// <param name="ActiveRuns">The tenant's root runs that are pending or running, when the quota was applied.</param>
public sealed record RunAdmission(RunAdmissionOutcome Outcome, RunRecord? Run, int ActiveRuns);
