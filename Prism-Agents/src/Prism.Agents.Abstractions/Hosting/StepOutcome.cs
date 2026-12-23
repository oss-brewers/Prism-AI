using System.Diagnostics.CodeAnalysis;

namespace Prism.Agents.Hosting;

/// <summary>What a step tells the run host to do next (design 08, section 1). Parking is an outcome, not a call: the engine returns
/// <see cref="Wait"/>, and the host raises each request in its own way and releases what it holds.</summary>
public abstract record StepOutcome
{
    private protected StepOutcome()
    {
    }

    /// <summary>The step is committed: checkpoint, then advance again.</summary>
    /// <param name="Next">The cursor of the next step.</param>
    [SuppressMessage("Naming", "CA1716:Identifiers should not match keywords", Justification = "The outcome's name in the port of design 08, section 1; C# is the surface.")]
    public sealed record Continue(RunCursor Next) : StepOutcome;

    /// <summary>The step waits for decisions or answers: park until every request has one, then advance the same step again with the answers
    /// in <see cref="IRunSegment.Answers"/>. Nothing of the step has executed, and nothing of it is committed.</summary>
    /// <param name="Resume">The cursor to advance when the answers are in: the same step.</param>
    /// <param name="Requests">What the step waits for.</param>
    public sealed record Wait(RunCursor Resume, IReadOnlyList<PendingRequest> Requests) : StepOutcome;

    /// <summary>Stop here until the run is resumed, such as for a suspended tenant.</summary>
    /// <param name="Resume">The cursor to advance on resumption.</param>
    /// <param name="Reason">Why, as a code of the error catalogue.</param>
    public sealed record Suspend(RunCursor Resume, string Reason) : StepOutcome;

    /// <summary>The run has ended: completed, failed or cancelled. Final: a host never retries a run whose step returned it (STA-15).</summary>
    /// <param name="Completion">How the run ended.</param>
    public sealed record Finished(RunCompletion Completion) : StepOutcome;

    /// <summary>Another segment committed this step first, such as one that took the run over after this one lost its lease (design 02,
    /// section 6; NFR-SCL-2). This segment has written nothing and executed nothing after it learnt it; the host gives the run up and
    /// advances nothing more.</summary>
    /// <param name="Cursor">The step that was superseded.</param>
    public sealed record Superseded(RunCursor Cursor) : StepOutcome;
}
