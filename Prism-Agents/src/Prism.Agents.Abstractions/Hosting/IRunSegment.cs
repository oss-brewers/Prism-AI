namespace Prism.Agents.Hosting;

/// <summary>What a run host lends the engine for as long as it holds the run (design 08, section 1).</summary>
/// <remarks>The events of a step (<c>EmitAsync</c>) join with WP-1.9.</remarks>
public interface IRunSegment
{
    /// <summary>The process that holds the run, for traces and logs. It names the segment's commits, so a host that repeats a step names it
    /// the same way and learns that a commit it had made is already applied.</summary>
    string HostInstance { get; }

    /// <summary>Shutdown or suspension: finish this step and start no other.</summary>
    bool StopRequested { get; }

    /// <summary>The answers to the requests of the <see cref="StepOutcome.Wait"/> that this segment resumes; none otherwise.</summary>
    IReadOnlyList<RequestAnswer> Answers { get; }
}
