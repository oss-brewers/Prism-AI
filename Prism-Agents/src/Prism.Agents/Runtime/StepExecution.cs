using System.Runtime.ExceptionServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.Models;
using Prism.Agents.Storage;

namespace Prism.Agents.Runtime;

/// <summary>One segment of one step, as the stepper and the tool pipeline share it (design 04, section 5.3). It is the step journal's seam
/// for the model chain (<see cref="IStepResponseJournal"/>, over <see cref="IStepJournal"/>): it answers the step's model call from the journal
/// when its response is recorded, so that a replayed step reaches neither the budget nor the gateway; it records a new response with the
/// screened calls (T1) before anything acts on it; and its <see cref="StepBarrier"/> answers every further request of the segment. It lives
/// for one call of <c>AdvanceAsync</c>: the stepper keeps nothing between two.</summary>
internal sealed class StepExecution(RunRecord run, AgentDefinition agent, int index, StepRecord? step, IStepJournal journal) : IStepResponseJournal
{
    private ExceptionDispatchInfo? _fault;

    public RunRecord Run { get; } = run;

    public AgentDefinition Agent { get; } = agent;

    public int Index { get; } = index;

    public IStepJournal Journal { get; } = journal;

    /// <summary>What the journal holds for the step: the response and its calls, once T1 is written or read.</summary>
    public StepRecord? Step { get; private set; } = step;

    /// <summary>The barrier of the segment.</summary>
    public StepBarrier Barrier { get; } = new();

    /// <summary>Whether the pipeline found a call that waits, so that nothing of the step executed.</summary>
    public bool Waits { get; private set; }

    /// <summary>Whether another segment recorded the step's response first: this one stops and writes nothing more.</summary>
    public bool IsSuperseded { get; private set; }

    /// <summary>Whether a write of the pipeline failed. The function-invoking client turns what its invoker throws into an error result for
    /// the model (probe B8), so the fault is kept here and thrown again when the inner agent returns: a step whose journal failed is not
    /// committed.</summary>
    public bool Faulted => _fault is not null;

    public ValueTask<ChatResponse?> FindAsync(RunModelContext context, CancellationToken ct)
    {
        if (Barrier.Holds())
        {
            return ValueTask.FromResult<ChatResponse?>(StepBarrier.Marker());
        }

        // A new object for every read, so that the function-invoking client never sees a response an earlier segment saw (WP-0.5).
        return ValueTask.FromResult(Step is { } recorded ? StepUsageReader.ToResponse(recorded.Response) : null);
    }

    public async ValueTask RecordAsync(RunModelContext context, StepModelResponse response, CancellationToken ct)
    {
        var record = StepUsageReader.ToRecord(response.Response, response.Report, Agent.Name, response.StartedAt, response.RespondedAt);
        var calls = StepCallScreener.Screen(Agent, Run.Id, Index, response.Response);
        await Journal.RecordResponseAsync(Run.Tenant, Run.Id, Index, record, calls, ct);

        // The journal keeps the first response of a step. One that is not this one was recorded by another segment.
        var recorded = (await Journal.ReadAsync(Run.Tenant, Run.Id, Index, ct)).Step;
        if (recorded is null || !JsonElement.DeepEquals(recorded.Response.Response, record.Response))
        {
            IsSuperseded = true;
            throw new StepSupersededException();
        }

        Step = recorded;
    }

    /// <summary>Notes that a call of the step waits for a decision.</summary>
    public void MarkWaiting() => Waits = true;

    /// <summary>Keeps the failure of the pipeline's writes; a later call is given the same failure, so it is the first.</summary>
    /// <param name="exception">The failure.</param>
    public void Fail(Exception exception) => _fault = ExceptionDispatchInfo.Capture(exception);

    /// <summary>Throws the pipeline's failure again, where there was one.</summary>
    public void ThrowIfFaulted() => _fault?.Throw();
}

/// <summary>Ends the framework's loop when the segment learns that another segment recorded its step's response; the stepper returns
/// <c>StepOutcome.Superseded</c>.</summary>
internal sealed class StepSupersededException : Exception
{
    public StepSupersededException()
        : base("Another segment recorded the step's response; this segment stops and writes nothing.")
    {
    }
}
