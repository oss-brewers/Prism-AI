using Prism.Agents.Tenancy;

namespace Prism.Agents.Hosting;

/// <summary>Ends a run that no step's commit ends, for a run host that decides the end itself: a cancellation, retries exhausted, a version
/// that is gone, a run the host lost (design 08, section 1; design 04, section 6). It is the engine's one place a run ends: it writes the end to
/// the run record once, ends the run's unfinished descendants, tells the agent's after-run hooks, and, given the segment that holds the run,
/// emits the run's last event through it. The first end written stands. Implemented by Prism.Agents, never by a host.</summary>
public interface IRunEndWriter
{
    /// <summary>Ends a run.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="completion">How it ends.</param>
    /// <param name="segment">The segment that holds the run, through which its last event is emitted; none when the host stores the event in
    /// its own way, or holds no segment.</param>
    /// <param name="ct">Cancels the write.</param>
    /// <returns>The end the run has: this one, or one written before.</returns>
    ValueTask<RunCompletion> EndAsync(TenantId tenant, RunId run, RunCompletion completion, IRunSegment? segment, CancellationToken ct);
}
