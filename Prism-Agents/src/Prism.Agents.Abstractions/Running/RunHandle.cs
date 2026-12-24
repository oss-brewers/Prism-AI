using System.Runtime.CompilerServices;
using System.Text.Json;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Tenancy;

namespace Prism.Agents;

/// <summary>A run that has been started (design 04, section 4): its identifier, its tenant and its session; its events and its result; and the
/// decisions, answers and cancellation that steer it. It is for the host application's own code, which has already decided that its caller may
/// steer this run: it checks no permission, and takes no caller. The events, answers and cancellation are the run host's; the result is read
/// from the journal when the host reports the run's end.</summary>
public sealed class RunHandle
{
    private readonly IRunHost _host;
    private readonly Func<CancellationToken, ValueTask<RunResult>> _readResult;
    private readonly TimeProvider _time;
    private readonly Lazy<Task<RunResult>> _completion;

    /// <summary>Creates a handle. The runner makes one for each run it starts or attaches to.</summary>
    /// <param name="id">The run.</param>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="session">The run's session.</param>
    /// <param name="host">The run host that holds the run.</param>
    /// <param name="readResult">Reads the result of the run once it has ended.</param>
    /// <param name="time">The clock that dates the answers given through the handle.</param>
    public RunHandle(RunId id, TenantId tenant, SessionId session, IRunHost host, Func<CancellationToken, ValueTask<RunResult>> readResult, TimeProvider time)
    {
        Id = id;
        Tenant = tenant;
        Session = session;
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _readResult = readResult ?? throw new ArgumentNullException(nameof(readResult));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _completion = new Lazy<Task<RunResult>>(() => WaitCoreAsync(CancellationToken.None), LazyThreadSafetyMode.ExecutionAndPublication);
    }

    /// <summary>The run.</summary>
    public RunId Id { get; }

    /// <summary>The run's tenant, fixed for the run.</summary>
    public TenantId Tenant { get; }

    /// <summary>The run's session.</summary>
    public SessionId Session { get; }

    /// <summary>The run's events from its first, then as they come, until the run ends. Text deltas are delivered live only: a reader that
    /// starts late has the stored events again and the deltas from then on. The events of the runs that this run started are left out; see
    /// <see cref="TreeEvents"/>.</summary>
    public IAsyncEnumerable<RunEvent> Events => ReadEventsAsync(0, CancellationToken.None);

    /// <summary>The events of the run's tree (design 04, section 10.1; ORC-6): the run's own and those of every run it started, in the order the
    /// host stored them, which is the order of each run's own events. Each names its run, its parent run and call, its agent and its parent's.</summary>
    public IAsyncEnumerable<RunEvent> TreeEvents => ReadEventsAsync(0, includeTree: true, CancellationToken.None);

    /// <summary>The run's result, when it has ended.</summary>
    public Task<RunResult> Completion => _completion.Value;

    /// <summary>The run's events after a sequence, then as they come, until the run ends.</summary>
    /// <param name="afterSequence">The last sequence the reader has.</param>
    /// <param name="ct">Ends the reading.</param>
    /// <returns>The events.</returns>
    public IAsyncEnumerable<RunEvent> ReadEventsAsync(long afterSequence, CancellationToken ct) => ReadEventsAsync(afterSequence, includeTree: false, ct);

    /// <summary>The run's events after a sequence, then as they come, until the run ends; with the events of the runs it started, where asked.</summary>
    /// <param name="afterSequence">The last sequence the reader has.</param>
    /// <param name="includeTree">Whether the events of the runs that this run started are included (ORC-6).</param>
    /// <param name="ct">Ends the reading.</param>
    /// <returns>The events.</returns>
    public async IAsyncEnumerable<RunEvent> ReadEventsAsync(long afterSequence, bool includeTree, [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var e in _host.ReadEventsAsync(Tenant, Id, afterSequence, follow: true, ct))
        {
            if (includeTree || e.Event.Run == Id)
            {
                yield return e.Event;
            }
        }
    }

    /// <summary>Waits for the run to end.</summary>
    /// <param name="ct">Stops the waiting; not the run.</param>
    /// <returns>The run's result.</returns>
    public async ValueTask<RunResult> WaitAsync(CancellationToken ct) => await Completion.WaitAsync(ct);

    /// <summary>Decides a tool call that waits for approval (design 08, section 4.7). The caller names who decided; the host records the name.</summary>
    /// <param name="requestId">The request, from <see cref="ApprovalRequestedEvent.RequestId"/>.</param>
    /// <param name="outcome">The decision.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task that completes when the decision is taken.</returns>
    /// <exception cref="AgentException"><c>run.not_waiting</c>: the run does not wait for this request.</exception>
    public ValueTask DecideAsync(string requestId, ApprovalOutcome outcome, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        ArgumentNullException.ThrowIfNull(outcome);
        return _host.AnswerAsync(Tenant, Id, new RequestAnswer(requestId, outcome, null, outcome.DecidedBy, _time.GetUtcNow()), ct);
    }

    /// <summary>Decides a tool call that waits for approval, naming the groups the decider holds, against which a host that enforces the approver
    /// rules matches a <c>group:&lt;name&gt;</c> assignee (design 08, section 4.7). The caller vouches for the name and the groups.</summary>
    /// <param name="requestId">The request, from <see cref="ApprovalRequestedEvent.RequestId"/>.</param>
    /// <param name="outcome">The decision.</param>
    /// <param name="deciderGroups">The groups the decider holds.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task that completes when the decision is taken.</returns>
    /// <exception cref="AgentException"><c>run.not_waiting</c>; <c>approval.decision_refused</c>: the approver rules do not admit the decision.</exception>
    public ValueTask DecideAsync(string requestId, ApprovalOutcome outcome, IReadOnlyList<string> deciderGroups, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        ArgumentNullException.ThrowIfNull(outcome);
        ArgumentNullException.ThrowIfNull(deciderGroups);
        return _host.AnswerAsync(Tenant, Id, new RequestAnswer(requestId, outcome, null, outcome.DecidedBy, _time.GetUtcNow()) { DeciderGroups = deciderGroups }, ct);
    }

    /// <summary>Answers a question that the run asked the user.</summary>
    /// <param name="requestId">The request, from <see cref="InputRequestedEvent.RequestId"/>.</param>
    /// <param name="answer">The answer.</param>
    /// <param name="answeredBy">Who answered.</param>
    /// <param name="ct">Cancels the call.</param>
    /// <returns>A task that completes when the answer is taken.</returns>
    /// <exception cref="AgentException"><c>run.not_waiting</c>: the run does not wait for this request.</exception>
    public ValueTask AnswerAsync(string requestId, JsonElement answer, string answeredBy, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        ArgumentException.ThrowIfNullOrWhiteSpace(answeredBy);
        return _host.AnswerAsync(Tenant, Id, new RequestAnswer(requestId, null, answer.Clone(), answeredBy, _time.GetUtcNow()), ct);
    }

    /// <summary>Cancels the run: the step in flight observes it, and the run ends with <see cref="RunEndReason.Cancelled"/>.</summary>
    /// <param name="reason">Why, for the record.</param>
    /// <param name="ct">Cancels the call; not the cancellation.</param>
    /// <returns>A task that completes when the cancellation is taken.</returns>
    /// <exception cref="AgentException"><c>run.already_ended</c>.</exception>
    public ValueTask CancelAsync(string? reason, CancellationToken ct) => _host.CancelAsync(Tenant, Id, reason, ct);

    // Follows the host from what it has stored until the run ends (its last event, or the end of the host's stream), then reads the result.
    private async Task<RunResult> WaitCoreAsync(CancellationToken ct)
    {
        if (await _host.GetStateAsync(Tenant, Id, ct) is { Status: not (RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled) } state)
        {
            await foreach (var e in _host.ReadEventsAsync(Tenant, Id, state.LastSequence, follow: true, ct))
            {
                if (e.Event is RunEndedEvent ended && ended.Run == Id)
                {
                    break;
                }
            }
        }

        return await _readResult(ct);
    }
}
