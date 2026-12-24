using Prism.Agents.Storage;

namespace Prism.Agents.Runtime;

/// <summary>Where a step stands when it is entered (design 04, section 5.4).</summary>
internal enum StepStanding
{
    /// <summary>Nothing is recorded: the step runs, and calls the model.</summary>
    Fresh,

    /// <summary>The response is recorded and nothing waits: the journal answers the model call, and each call is replayed or run.</summary>
    Replay,

    /// <summary>A call waits for a decision that has not been made: the step waits again, and nothing of it executes.</summary>
    Waiting,

    /// <summary>The step is committed: it is skipped whole.</summary>
    Committed,
}

/// <summary>What the tool pipeline does with one call of a step (design 04, section 5.4).</summary>
internal enum CallAction
{
    /// <summary>Execute the tool: it has no result, and nothing keeps it from running.</summary>
    Execute,

    /// <summary>Return the recorded result; the tool is not executed again (STA-14).</summary>
    ReturnResult,

    /// <summary>Return the denial as the result.</summary>
    ReturnDenial,

    /// <summary>Return the rejection as the result.</summary>
    ReturnRejection,
}

/// <summary>Reads the journal for a step and decides, for each row of the replay table of design 04, section 5.4, what is skipped, what is
/// repeated and what waits for a person: a committed step is skipped whole; a recorded response is reused; a call with a recorded result is not
/// run again; a call with no result is run (again), with the same call id, and a call that can change state is counted as a new attempt
/// (STA-4, at least once); a denied or rejected call returns its denial or rejection; a call that waits keeps the whole step waiting.</summary>
internal static class StepReplayPlanner
{
    /// <summary>Where the step stands.</summary>
    /// <param name="run">The run's record.</param>
    /// <param name="index">The step's index.</param>
    /// <param name="step">What the journal holds for the step.</param>
    /// <returns>Where it stands.</returns>
    public static StepStanding Enter(RunRecord run, int index, StepRecord? step)
    {
        if (index < run.NextStep || step?.State == StepState.Committed)
        {
            return StepStanding.Committed;
        }

        if (step is null)
        {
            return StepStanding.Fresh;
        }

        return Waiting(step).Count > 0 ? StepStanding.Waiting : StepStanding.Replay;
    }

    /// <summary>The calls of a step that wait for a decision, or for the user's answer to a question (<c>ask_user</c>, WP-4.10): if any does, no call of the response executes until every decision is in, in
    /// serial and concurrent mode alike (design 04, section 5.5).</summary>
    /// <param name="step">The step.</param>
    /// <returns>The calls that wait, in order.</returns>
    public static IReadOnlyList<ToolCallView> Waiting(StepRecord step)
    {
        return [.. step.Calls.Where(c => !c.IsSettled && (c.Verdict == ToolVerdict.Input || (c.Verdict == ToolVerdict.Approval && c.Decision is null))).OrderBy(c => c.Ordinal)];
    }

    /// <summary>What the pipeline does with a call of a step that does not wait (<see cref="Waiting"/> is empty). A call that needs approval
    /// runs only once it is approved; one that is not is returned its rejection, whatever else the journal says of it.</summary>
    /// <param name="call">The call, as the journal holds it.</param>
    /// <returns>The action.</returns>
    public static CallAction Plan(ToolCallView call)
    {
        return call.State switch
        {
            ToolCallState.Completed or ToolCallState.Failed => CallAction.ReturnResult,
            ToolCallState.Denied => CallAction.ReturnDenial,
            ToolCallState.Rejected => CallAction.ReturnRejection,
            _ when call.Verdict == ToolVerdict.Deny => CallAction.ReturnDenial,
            _ when call.Verdict == ToolVerdict.Approval && call.Decision != ToolDecisionKind.Approved => CallAction.ReturnRejection,
            _ => CallAction.Execute,
        };
    }
}
