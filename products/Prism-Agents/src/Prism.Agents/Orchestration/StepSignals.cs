using Prism.Agents.Hosting;

namespace Prism.Agents.Orchestration;

/// <summary>What a tool that runs a child run inside a step tells the step, which is not a result of the call (design 04, section 10.2): the
/// child waits, or the child could not be advanced. The tool pipeline records no result for either; the step's invoker turns the first into
/// the step's wait and the second into the step's failure, so that the call runs again when the step is entered again.</summary>
internal abstract class StepSignalException : Exception
{
    private protected StepSignalException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

/// <summary>The child run of a call waits for a decision or an answer: the calling step waits with the child's requests, and executes nothing
/// more of its response (design 04, sections 5.5 and 10.2). When they are answered the calling step is entered again, the call runs again,
/// finds its child, and the child goes on from its journal.</summary>
internal sealed class ChildRunWaitsException(IReadOnlyList<PendingRequest> requests)
    : StepSignalException("The child run waits; the calling step waits with it.")
{
    /// <summary>What the child waits for, each naming the run whose step waits.</summary>
    public IReadOnlyList<PendingRequest> Requests { get; } = requests;
}

/// <summary>The child run of a call could not be advanced: a write of its journal or of its record failed, or it stopped without an end. The
/// failure is the calling step's, as a failed write of its own journal is, and no result is recorded for the call: a step entered again runs
/// the call again, which finds its child and goes on from the child's journal.</summary>
internal sealed class ChildRunFaultException(Exception inner)
    : StepSignalException("The child run could not be advanced; the calling step fails with it.", inner);
