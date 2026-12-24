namespace Prism.Agents.Hosting;

/// <summary>What a run host asks of the engine (design 08, section 1; ADR-005): advance a run by exactly one step. Implemented by Prism.Agents,
/// never by a host. It keeps no state between two calls: everything it needs is in the cursor and the stores, so any instance can advance any
/// step, and a step advanced twice is a replay, not a repeat (design 04, section 5.4; STA-2).</summary>
public interface IRunStepper
{
    /// <summary>Advances the run by one step: reads the journal, calls the model unless the step's response is recorded, executes the calls
    /// the response requested unless their results are recorded, and commits the step. A cursor whose step is already committed returns
    /// <see cref="StepOutcome.Continue"/> at once and does nothing else.</summary>
    /// <param name="cursor">Where the run is.</param>
    /// <param name="segment">What the host lends the engine while it holds the run.</param>
    /// <param name="ct">Cancels the step in flight.</param>
    /// <returns>What the host does next.</returns>
    ValueTask<StepOutcome> AdvanceAsync(RunCursor cursor, IRunSegment segment, CancellationToken ct);
}
