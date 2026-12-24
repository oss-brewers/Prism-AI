using Prism.Agents.Events;

namespace Prism.Agents.Hosting;

/// <summary>What a run host lends the engine for as long as it holds the run (design 08, section 1).</summary>
public interface IRunSegment
{
    /// <summary>The process that holds the run, for traces and logs. It names the segment's commits, so a host that repeats a step names it
    /// the same way and learns that a commit it had made is already applied.</summary>
    string HostInstance { get; }

    /// <summary>Shutdown or suspension: finish this step and start no other.</summary>
    bool StopRequested { get; }

    /// <summary>The answers to the requests of the <see cref="StepOutcome.Wait"/> that this segment resumes; none otherwise.</summary>
    IReadOnlyList<RequestAnswer> Answers { get; }

    /// <summary>Emits an event of the run (design 04, section 7). The host gives a stored event the next sequence of the run and stores it
    /// before it delivers it; a transient event, a text delta, is delivered live and never stored. A reader that falls behind may slow its own
    /// run, never another.</summary>
    /// <param name="runEvent">The event, with the sequence 0: the host sets it.</param>
    /// <param name="ct">Cancels the emission.</param>
    /// <returns>A task that completes when the event is stored, or delivered for a transient one.</returns>
    ValueTask EmitAsync(RunEvent runEvent, CancellationToken ct);
}
