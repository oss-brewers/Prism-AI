namespace Prism.Agents.PrismWorkflow;

/// <summary>Which edge of the run graph a <see cref="TurnSignal"/> takes (design 08, section 3.3).</summary>
public enum TurnSignalKind
{
    /// <summary>The step is committed and another follows: back to the turn.</summary>
    Advance,

    /// <summary>The step waits for the user's answer: to the port <c>input</c>.</summary>
    Input,

    /// <summary>The user answered: from the port <c>input</c> back to the turn.</summary>
    Answered,

    /// <summary>The run has completed: to the finish.</summary>
    Finished,
}
