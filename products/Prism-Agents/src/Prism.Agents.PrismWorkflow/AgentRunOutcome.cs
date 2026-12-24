using Prism.Agents.Runs;

namespace Prism.Agents.PrismWorkflow;

/// <summary>The result an instance of the run graph completes with (design 08, section 3.3): how the run ended, and nothing that is content.
/// The output is in the run's record and journal.</summary>
/// <param name="Status">The run's terminal status.</param>
/// <param name="Reason">Why it ended.</param>
/// <param name="Steps">The steps it took.</param>
public sealed record AgentRunOutcome(RunStatus Status, RunEndReason Reason, int Steps);
