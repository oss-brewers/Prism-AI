using System.Threading.Channels;
using Prism.Agents.Events;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Hosting.InProcess;

/// <summary>One run as the in-process host holds it (design 08, section 2): its status, what it waits for, its bounded event log and its
/// readers, and the signals that park and wake it. It is the segment the host lends the stepper (<see cref="IRunSegment"/>): every stored event
/// takes the run's next sequence and is in the log before any reader has it, and a reader that falls behind its bounded buffer slows this run
/// and no other.</summary>
internal sealed class InProcessRun : IRunSegment, IDisposable
{
    private readonly Lock _gate = new();
    private readonly SemaphoreSlim _emitting = new(1, 1);
    private readonly InProcessRunHost _host;
    private readonly LinkedList<RunHostEvent> _log = new();
    private readonly List<Channel<RunHostEvent>> _readers = [];
    private readonly HashSet<string> _answered = new(StringComparer.Ordinal);
    private readonly Dictionary<string, RequestAnswer> _answers = new(StringComparer.Ordinal);
    private List<PendingRequest> _pending = [];
    private TaskCompletionSource? _allAnswered;
    private TaskCompletionSource? _resume;
    private ITimer? _retention;
    private bool _ended;
    private long _dropped;

    public InProcessRun(InProcessRunHost host, TenantId tenant, RunId run, DateTimeOffset at)
    {
        _host = host;
        Tenant = tenant;
        Run = run;
        StatusAt = at;
        HostReference = $"{InProcessRunHost.HostId}/{host.Instance}/{run}";
    }

    public TenantId Tenant { get; }

    public RunId Run { get; }

    public string HostReference { get; }

    /// <summary>The run's record when the host started it: its agent, version, session and lineage, for the host's own events.</summary>
    public RunRecord? Record { get; set; }

    public bool Started { get; private set; }

    /// <summary>Marks the run started: true for the first start, false for a duplicate.</summary>
    public bool TryStart()
    {
        lock (_gate)
        {
            if (Started)
            {
                return false;
            }

            Started = true;
            return true;
        }
    }

    public RunStatus Status { get; private set; } = RunStatus.Pending;

    public DateTimeOffset StatusAt { get; private set; }

    public long LastSequence { get; private set; }

    public Task? Loop { get; set; }

    /// <summary>Cancels the step in flight and any park: a caller's cancellation, or the host's shutdown at its deadline.</summary>
    public CancellationTokenSource Cancellation { get; } = new();

    public bool CancelRequested { get; private set; }

    /// <summary>Whether a step is in flight: the stepper holds the run. Outside a step the run is parked, suspended or waiting to retry, and a
    /// shutdown ends it at once.</summary>
    public bool InStep { get; set; }

    /// <summary>Whether the host has forgotten the run (MEM-6): its loop stops and writes nothing more.</summary>
    public bool Erased { get; private set; }

    public string? CancelReason { get; private set; }

    public bool SuspendRequested { get; private set; }

    public string? SuspendReason { get; private set; }

    /// <summary>Set when the run has ended, with how it ended, or null when the host gave it up to another segment.</summary>
    public TaskCompletionSource<RunCompletion?> Ended { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public bool IsTerminal => Status is RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled || _ended;

    public string HostInstance => _host.Instance;

    public bool StopRequested => SuspendRequested || _host.Stopping;

    public IReadOnlyList<RequestAnswer> Answers { get; set; } = [];

    /// <summary>The approvals of the park the run is in, whose approver rules and expiry the host enforces (WP-4.11); null when it is not parked
    /// on an approval.</summary>
    public InProcessApprovals? Approvals { get; set; }

    public IReadOnlyList<PendingRequest> Pending
    {
        get
        {
            lock (_gate)
            {
                return [.. _pending];
            }
        }
    }

    public async ValueTask EmitAsync(RunEvent runEvent, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(runEvent);

        // One emission at a time, numbered and delivered in one order: calls that run side by side (WP-1.11) emit through the same segment, and a
        // reader sees the sequences in order.
        await _emitting.WaitAsync(ct);
        try
        {
            await EmitCoreAsync(runEvent, ct);
        }
        finally
        {
            _emitting.Release();
        }
    }

    private async ValueTask EmitCoreAsync(RunEvent runEvent, CancellationToken ct)
    {
        // The host's own events of a dry run (run.started, approval.requested, …) say so, as the stepper's do (design 04, section 9.5; WP-1.11).
        runEvent = Record is { DryRun: true } && !runEvent.DryRun ? runEvent with { DryRun = true } : runEvent;
        RunHostEvent delivered;
        Channel<RunHostEvent>[] readers;
        lock (_gate)
        {
            if (runEvent.IsTransient)
            {
                delivered = new RunHostEvent(Run, 0, runEvent.At, runEvent with { Sequence = 0 });
            }
            else
            {
                var sequence = ++LastSequence;
                delivered = new RunHostEvent(Run, sequence, runEvent.At, runEvent with { Sequence = sequence });
                _log.AddLast(delivered);
                while (_log.Count > _host.Options.EventLogCapacity)
                {
                    _log.RemoveFirst();
                    _dropped = _log.First!.Value.Sequence - 1;
                }
            }

            readers = [.. _readers];
        }

        foreach (var reader in readers)
        {
            try
            {
                await reader.Writer.WriteAsync(delivered, ct);
            }
            catch (ChannelClosedException)
            {
                // The reader left; its run goes on.
            }
        }

        // The host's lifecycle handlers are told of a stored lifecycle event once it is delivered, in the run's order (STA-8; WP-4.3).
        await _host.DeliverLifecycleAsync(Tenant, delivered, ct);
    }

    /// <summary>Subscribes a reader: the stored events after a sequence, the gap where the log no longer holds some, and, to follow, a channel
    /// that receives every event emitted from now on. The log and the channel are taken under one lock, so no event is lost or delivered twice.</summary>
    public (IReadOnlyList<RunHostEvent> Stored, (long First, long Last)? Gap, Channel<RunHostEvent>? Live) Subscribe(long afterSequence, bool follow)
    {
        lock (_gate)
        {
            var stored = _log.Where(e => e.Sequence > afterSequence).ToList();
            (long, long)? gap = _dropped > afterSequence ? (afterSequence + 1, _dropped) : null;
            if (!follow || _ended)
            {
                return (stored, gap, null);
            }

            var live = Channel.CreateBounded<RunHostEvent>(new BoundedChannelOptions(_host.Options.ReaderBufferCapacity)
            {
                FullMode = BoundedChannelFullMode.Wait,
                SingleReader = true,
                SingleWriter = true,
            });
            _readers.Add(live);
            return (stored, gap, live);
        }
    }

    public void Unsubscribe(Channel<RunHostEvent> reader)
    {
        lock (_gate)
        {
            _readers.Remove(reader);
        }

        reader.Writer.TryComplete();
    }

    public void SetStatus(RunStatus status, DateTimeOffset at)
    {
        lock (_gate)
        {
            Status = status;
            StatusAt = at;
        }
    }

    /// <summary>Parks the run on requests: the task completes when every request has an answer.</summary>
    public Task Park(IReadOnlyList<PendingRequest> requests)
    {
        lock (_gate)
        {
            _pending = [.. requests];
            _answers.Clear();
            _allAnswered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            if (_pending.Count == 0)
            {
                _allAnswered.TrySetResult();
            }

            return _allAnswered.Task;
        }
    }

    /// <summary>The answers of the park, in the order of its requests, and the park cleared.</summary>
    public IReadOnlyList<RequestAnswer> TakeAnswers()
    {
        lock (_gate)
        {
            var answers = _pending.Select(p => _answers[p.RequestId]).ToList();
            _pending = [];
            _answers.Clear();
            _allAnswered = null;
            return answers;
        }
    }

    /// <summary>Takes an answer: true when it is new and the run waits for it, false when the request was answered before.</summary>
    /// <exception cref="AgentException"><c>run.not_waiting</c>.</exception>
    public bool Answer(RequestAnswer answer)
    {
        lock (_gate)
        {
            if (_answered.Contains(answer.RequestId))
            {
                return false;
            }

            if (_allAnswered is null || !_pending.Any(p => string.Equals(p.RequestId, answer.RequestId, StringComparison.Ordinal)))
            {
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotWaiting,
                    $"The run '{Run}' does not wait for the request '{answer.RequestId}'."));
            }

            _answered.Add(answer.RequestId);
            _answers[answer.RequestId] = answer;
            if (_pending.All(p => _answers.ContainsKey(p.RequestId)))
            {
                _allAnswered.TrySetResult();
            }

            return true;
        }
    }

    public void RequestCancel(string? reason)
    {
        lock (_gate)
        {
            if (IsTerminal)
            {
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunAlreadyEnded, $"The run '{Run}' has ended; it cannot be cancelled."));
            }

            if (CancelRequested)
            {
                return;
            }

            CancelRequested = true;
            CancelReason = reason;
        }

        Cancellation.Cancel();
    }

    public void RequestSuspend(string? reason)
    {
        lock (_gate)
        {
            if (IsTerminal)
            {
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunAlreadyEnded, $"The run '{Run}' has ended; it cannot be suspended."));
            }

            SuspendRequested = true;
            SuspendReason = reason;
        }
    }

    /// <summary>Suspends the run: its status becomes suspended and the suspension's signal is armed in one step, so a resume that arrives at any
    /// point after it wakes the run. Null when an operator's suspension was resumed before the loop came to it: the run goes on.</summary>
    /// <param name="requested">Whether the suspension is an operator's request (<see cref="RequestSuspend"/>) rather than the step's.</param>
    /// <param name="at">When the run was suspended.</param>
    /// <returns>The task of the suspension, which completes when the run is resumed, or null.</returns>
    public Task? BeginSuspension(bool requested, DateTimeOffset at)
    {
        lock (_gate)
        {
            if (requested && !SuspendRequested)
            {
                return null;
            }

            Status = RunStatus.Suspended;
            StatusAt = at;
            _resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _resume.Task;
        }
    }

    /// <exception cref="AgentException"><c>run.not_suspended</c>.</exception>
    public void Resume()
    {
        TaskCompletionSource? resume;
        lock (_gate)
        {
            if (!SuspendRequested && Status != RunStatus.Suspended)
            {
                throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotSuspended, $"The run '{Run}' is not suspended."));
            }

            SuspendRequested = false;
            SuspendReason = null;
            resume = _resume;
            _resume = null;
        }

        resume?.TrySetResult();
    }

    /// <summary>Ends the run in the host: every reader is told the run has ended, and the entry is dropped after the retention.</summary>
    public void End(RunCompletion? completion, DateTimeOffset at)
    {
        Channel<RunHostEvent>[] readers;
        lock (_gate)
        {
            _ended = true;
            if (completion is not null)
            {
                Status = completion.Status;
                StatusAt = at;
            }

            _pending = [];
            readers = [.. _readers];
            _readers.Clear();
        }

        foreach (var reader in readers)
        {
            reader.Writer.TryComplete();
        }

        Ended.TrySetResult(completion);
        _retention = _host.Time.CreateTimer(_ => _host.Forget(this), null, _host.Options.FinishedRetention, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Forgets the run: its loop stops at once, writing nothing more, and its readers are let go.</summary>
    public void Erase()
    {
        Channel<RunHostEvent>[] readers;
        lock (_gate)
        {
            Erased = true;
            readers = [.. _readers];
            _readers.Clear();
            _log.Clear();
        }

        foreach (var reader in readers)
        {
            reader.Writer.TryComplete();
        }

        Cancellation.Cancel();
    }

    public void Dispose()
    {
        _retention?.Dispose();
        Cancellation.Dispose();
        _emitting.Dispose();
    }
}
