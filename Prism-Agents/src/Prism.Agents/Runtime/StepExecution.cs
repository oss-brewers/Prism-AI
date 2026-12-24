using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Prism.Agents.Hosting;
using Prism.Agents.Models;
using Prism.Agents.Storage;
using Prism.Agents.Tools;

namespace Prism.Agents.Runtime;

/// <summary>One segment of one step, as the stepper and the tool pipeline share it (design 04, section 5.3). It is the step journal's seam
/// for the model chain (<see cref="IStepResponseJournal"/>, over <see cref="IStepJournal"/>): it answers the step's model call from the journal
/// when its response is recorded, so that a replayed step reaches neither the budget nor the gateway; it records a new response with the
/// screened calls (T1) before anything acts on it; and its <see cref="StepBarrier"/> answers every further request of the segment. It lives
/// for one call of <c>AdvanceAsync</c>: the stepper keeps nothing between two.</summary>
internal sealed class StepExecution(RunRecord run, AgentDefinition agent, int index, StepRecord? step, IStepJournal journal, IServiceProvider? services = null)
    : IStepResponseJournal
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

    /// <summary>Where the segment's events go; none for a segment that emits nothing.</summary>
    public RunEventWriter? Events { get; init; }

    /// <summary>Whether this segment recorded the step's response (T1), rather than finding it in the journal: only then are its
    /// <c>model.completed</c> and the denials of its screening emitted.</summary>
    public bool RecordedHere { get; private set; }

    /// <summary>The calls whose decision this segment wrote (T2): only their rejections are emitted by it.</summary>
    public ISet<string> DecidedHere { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>How the run ends because of what happened in the step, such as a failed tool that ends the run (design 04, section 6); null
    /// while nothing ends it.</summary>
    public RunCompletion? Ending { get; private set; }

    /// <summary>Whether the step that ends the run can be committed: every call of its response is settled.</summary>
    public bool EndingCommits { get; private set; }

    /// <summary>Whether a write of the pipeline failed. The function-invoking client turns what its invoker throws into an error result for
    /// the model (probe B8), so the fault is kept here and thrown again when the inner agent returns: a step whose journal failed is not
    /// committed.</summary>
    public bool Faulted => _fault is not null;

    /// <summary>The host's services, which screening reads the tenant's settings and its seams from (WP-2.2).</summary>
    public IServiceProvider? Services { get; } = services;

    /// <summary>The tools this segment offered the model for the step (WP-2.5); null until the model is about to be called.</summary>
    public StepToolSet? Offered { get; private set; }

    public async ValueTask<ChatOptions?> OfferAsync(RunModelContext context, IEnumerable<ChatMessage> messages, ChatOptions? options, CancellationToken ct)
    {
        Offered = await StepToolSet.SelectAsync(Agent, Run, Index, [.. messages], Logger(), ct);
        return Offered.Apply(options);
    }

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

        // Screening (WP-2.2) decides each call before anything acts on it; the tools the step offered (WP-2.5) go in the request manifest.
        var services = Services ?? throw new InvalidOperationException("A step that records a response screens its calls, and needs the host's services.");
        var screened = await StepCallScreener.ScreenAsync(services, Run, Agent, Index, response.Response, Offered?.Offered,
            services.GetService<TimeProvider>() ?? TimeProvider.System, Logger(), ct);
        record = Offered is { } offered ? record with { RequestManifest = offered.Manifest() } : record;
        var calls = Limit(screened, Run.Limits.MaxToolCallsPerStep);
        await Journal.RecordResponseAsync(Run.Tenant, Run.Id, Index, record, calls, ct);

        // The journal keeps the first response of a step. One that is not this one was recorded by another segment.
        var recorded = (await Journal.ReadAsync(Run.Tenant, Run.Id, Index, ct)).Step;
        if (recorded is null || !JsonElement.DeepEquals(recorded.Response.Response, record.Response))
        {
            IsSuperseded = true;
            throw new StepSupersededException();
        }

        Step = recorded;
        RecordedHere = true;
        if (Events is { } events)
        {
            await events.ModelCompletedAsync(Index, recorded.Response, ct);

            // A denied call never runs, and one of a tool the agent does not have is answered by the framework's client without reaching the
            // pipeline (design 04, section 5.6): its outcome is known at screening, and emitted once, by the segment that screened it.
            foreach (var denied in recorded.Calls.Where(c => c.Verdict == ToolVerdict.Deny))
            {
                await events.ToolCompletedAsync(Index, denied, Prism.Agents.Events.ToolCallOutcome.Denied, null, null, ct);
            }
        }
    }

    /// <summary>Ends the run because of what happened in the step.</summary>
    /// <param name="completion">How it ends.</param>
    /// <param name="commits">Whether every call of the step is settled, so that the step is committed with the end.</param>
    public void EndRun(RunCompletion completion, bool commits)
    {
        Ending ??= completion;
        EndingCommits = commits;
    }

    // A response may ask for at most MaxToolCallsPerStep calls (design 04, section 6): the calls beyond the limit are denied at screening, and the
    // model is told why; the others run as screened.
    private static IReadOnlyList<ToolCallRecord> Limit(IReadOnlyList<ToolCallRecord> calls, int limit)
    {
        if (calls.Count <= limit)
        {
            return calls;
        }

        return [.. calls.Select((c, i) => i < limit ? c : c with
        {
            Verdict = ToolVerdict.Deny,
            VerdictReason = string.Create(CultureInfo.InvariantCulture, $"The response asked for {calls.Count} tool calls; a step runs at most {limit} (MaxToolCallsPerStep), so this call did not run."),
            ApprovalRef = null,
        })];
    }

    private ILogger Logger() => Services?.GetService<ILoggerFactory>()?.CreateLogger<StepExecution>() ?? (ILogger)NullLogger.Instance;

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
