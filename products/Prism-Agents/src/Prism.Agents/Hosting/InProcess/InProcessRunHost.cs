using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Prism.Agents.Events;
using Prism.Agents.Runs;
using Prism.Agents.Runtime;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;

namespace Prism.Agents.Hosting.InProcess;

/// <summary>The in-process run host (design 08, section 2; STA-10, STA-11, DX-1): each run is a task that advances it with
/// <see cref="IRunStepper"/> in a loop until it finishes. No thread is held while a model, a tool or a person is awaited (NFR-PERF-3). It holds
/// each run's status, what it waits for and a bounded log of its events in memory, parks a run that waits and resumes it on an answer, suspends
/// and resumes it between steps, and cancels it through the step's token. It projects each status onto the run record, which follows it
/// (ADR-018). It gives no durability, and says so (<see cref="RunHostDescriptor.Durable"/> is false): on shutdown it starts no new step, lets the
/// step in flight commit until the deadline, and ends the runs that cannot continue with <c>host.lost</c>.</summary>
/// <remarks>Expiry of a request with a time limit joins with WP-4.6 and WP-4.11, which give a request its approver rules; the start-up sweep that
/// marks runs left in flight by a stopped process as <c>host.lost</c> needs the management reader (WP-1.13, WP-3.6).</remarks>
internal sealed class InProcessRunHost : IRunHost, IAsyncDisposable
{
    public const string HostId = "in-process";

    private readonly ConcurrentDictionary<(TenantId Tenant, RunId Run), InProcessRun> _runs = new();
    private readonly IRunStepper _stepper;
    private readonly IRunStore _store;
    private readonly IStepJournal _journal;
    private readonly ILogger _logger;
    private readonly IServiceProvider? _services;
    private readonly ApprovalsOptions _approvalOptions;
    private volatile bool _stopping;
    private IRunLifecycleHandler[]? _handlers;

    public InProcessRunHost(IRunStepper stepper, IRunStore store, IStepJournal journal, IOptions<PrismAgentsOptions> options, TimeProvider time, ILoggerFactory? loggers = null,
        IServiceProvider? services = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _services = services;
        _approvalOptions = options.Value.Approvals;
        _stepper = stepper ?? throw new ArgumentNullException(nameof(stepper));
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _journal = journal ?? throw new ArgumentNullException(nameof(journal));
        Time = time ?? throw new ArgumentNullException(nameof(time));
        Options = options.Value.RunHost.InProcess;
        Instance = Options.HostInstance ?? string.Create(CultureInfo.InvariantCulture, $"{Environment.MachineName}:{Environment.ProcessId}");
        _logger = loggers?.CreateLogger<InProcessRunHost>() ?? (ILogger)NullLogger.Instance;
    }

    /// <remarks>The host enforces the approver rules, the quorum and the expiry of a request (WP-4.11): <see cref="RunHostCapabilities.ApproverRules"/>.
    /// It is not durable: a pending approval is lost with the process.</remarks>
    public RunHostDescriptor Descriptor { get; } = new(HostId, Durable: false, RunHostCapabilities.OperatorSuspend | RunHostCapabilities.Erase | RunHostCapabilities.ApproverRules);

    /// <summary>This process, as the commits of its segments name it.</summary>
    public string Instance { get; }

    public InProcessRunHostOptions Options { get; }

    public TimeProvider Time { get; }

    /// <summary>Whether the host is stopping: it starts no run and no step.</summary>
    public bool Stopping => _stopping;

    /// <summary>The runs the host holds, finished ones included until their retention ends.</summary>
    public int Count => _runs.Count;

    public async ValueTask<RunHostStart> StartAsync(RunHostStartRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_stopping)
        {
            throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.HostStartRefused, "The in-process host is stopping; it starts no run."));
        }

        var entry = _runs.GetOrAdd((request.Tenant, request.Run), key => new InProcessRun(this, key.Tenant, key.Run, Time.GetUtcNow()));
        if (!entry.TryStart())
        {
            return new RunHostStart(true, entry.HostReference);
        }

        try
        {
            entry.Record = await _store.GetAsync(request.Tenant, request.Run, ct)
                ?? throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotFound, $"The tenant '{request.Tenant}' has no run '{request.Run}' to start."));
            await _store.SetHostReferenceAsync(request.Tenant, request.Run, entry.HostReference, ct);
        }
        catch
        {
            _runs.TryRemove(new KeyValuePair<(TenantId, RunId), InProcessRun>((request.Tenant, request.Run), entry));
            entry.Dispose();
            throw;
        }

        // Interactive and detached alike begin at once: this process is the only instance.
        entry.Loop = Task.Run(() => LoopAsync(entry), CancellationToken.None);
        return new RunHostStart(false, entry.HostReference);
    }

    public async ValueTask AnswerAsync(TenantId tenant, RunId run, RequestAnswer answer, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(answer);
        var entry = Find(tenant, run);
        if (answer.Approval is null || entry.Approvals is not { } approvals || !approvals.Requests.Contains(answer.RequestId))
        {
            entry.Answer(answer);
            return;
        }

        // A decision counts only when the approver rules admit it (WP-4.11); a refusal is audited, and changes nothing. One that counts towards a
        // quorum not yet reached, or comes after the request was settled, changes nothing either.
        RequestAnswer? settled;
        try
        {
            settled = approvals.Decide(answer, entry.Record?.User?.ToString());
        }
        catch (AgentException refused) when (refused.Error.Code == AgentErrorCodes.ApprovalDecisionRefused)
        {
            await approvals.AuditAsync(Audit.AuditActions.ApprovalDecisionRefused, answer.RequestId, answer.Approval.DecidedBy, Audit.AuditOutcomes.Denied, null, ct);
            throw;
        }

        if (settled is not null)
        {
            entry.Answer(settled);
        }
    }

    public ValueTask CancelAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct)
    {
        Find(tenant, run).RequestCancel(reason);
        return ValueTask.CompletedTask;
    }

    public ValueTask SuspendAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct)
    {
        Find(tenant, run).RequestSuspend(reason);
        return ValueTask.CompletedTask;
    }

    public ValueTask ResumeAsync(TenantId tenant, RunId run, string? reason, CancellationToken ct)
    {
        Find(tenant, run).Resume();
        return ValueTask.CompletedTask;
    }

    public ValueTask<RunHostState?> GetStateAsync(TenantId tenant, RunId run, CancellationToken ct)
    {
        return ValueTask.FromResult(_runs.TryGetValue((tenant, run), out var entry) && entry.Started
            ? new RunHostState(run, entry.Status, entry.StatusAt, entry.HostReference, entry.LastSequence, entry.Pending)
            : null);
    }

    public async IAsyncEnumerable<RunHostEvent> ReadEventsAsync(TenantId tenant, RunId run, long afterSequence, bool follow, [EnumeratorCancellation] CancellationToken ct)
    {
        if (!_runs.TryGetValue((tenant, run), out var entry))
        {
            yield break;
        }

        await foreach (var e in ReadAsync(entry, entry.Subscribe(afterSequence, follow), ct))
        {
            yield return e;
        }
    }

    /// <summary>Follows a run from its first event, text deltas included, before the run is started: the subscription is taken now, so no event
    /// emitted after this call is missed. The runner's streaming path uses it (design 04, section 7.2).</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="ct">Ends the reading.</param>
    /// <returns>The events.</returns>
    public IAsyncEnumerable<RunHostEvent> Follow(TenantId tenant, RunId run, CancellationToken ct)
    {
        var entry = _runs.GetOrAdd((tenant, run), key => new InProcessRun(this, key.Tenant, key.Run, Time.GetUtcNow()));
        return ReadAsync(entry, entry.Subscribe(0, follow: true), ct);
    }

    /// <summary>Follows a run this host holds from after a sequence, text deltas included: the subscription is taken now, before what the caller
    /// does next, such as answering the request the run waits for, so no event emitted after this call is missed (design 04, section 7.2). A
    /// subscription that is not read must be left, or the run would wait for its reader once the reader's buffer is full.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="run">The run.</param>
    /// <param name="afterSequence">The last sequence the reader has.</param>
    /// <param name="ct">Ends the reading.</param>
    /// <returns>The events and the way to leave them unread; null when the host does not hold the run.</returns>
    internal (IAsyncEnumerable<RunHostEvent> Events, Action Leave)? FollowFrom(TenantId tenant, RunId run, long afterSequence, CancellationToken ct)
    {
        if (!_runs.TryGetValue((tenant, run), out var entry))
        {
            return null;
        }

        var subscription = entry.Subscribe(afterSequence, follow: true);
        void Leave()
        {
            if (subscription.Live is { } live)
            {
                entry.Unsubscribe(live);
            }
        }

        return (ReadAsync(entry, subscription, ct), Leave);
    }

    public ValueTask EraseAsync(TenantId tenant, RunId run, CancellationToken ct)
    {
        if (_runs.TryRemove((tenant, run), out var entry))
        {
            Drop(entry);
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask EraseTenantAsync(TenantId tenant, CancellationToken ct)
    {
        foreach (var key in _runs.Keys.Where(k => k.Tenant == tenant).ToList())
        {
            if (_runs.TryRemove(key, out var entry))
            {
                Drop(entry);
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <summary>Starts no new run and no new step (<see cref="IRunSegment.StopRequested"/>), on <c>ApplicationStopping</c>.</summary>
    public void RequestStop() => _stopping = true;

    /// <summary>Shuts the host down (design 08, section 2): no new step starts; a parked run, which cannot continue, ends with <c>host.lost</c> at
    /// once; a step in flight may commit until the deadline, and is cancelled when it passes; every run that cannot continue ends with
    /// <c>host.lost</c>.</summary>
    /// <param name="deadline">Passes at the shutdown's deadline.</param>
    /// <returns>A task that completes when no run is in flight.</returns>
    public async Task ShutdownAsync(CancellationToken deadline)
    {
        _stopping = true;
        var loops = new List<Task>();
        foreach (var entry in _runs.Values)
        {
            if (entry.Loop is not { IsCompleted: false } loop)
            {
                continue;
            }

            loops.Add(loop);
            if (!entry.InStep)
            {
                // Parked, suspended or waiting to retry: it cannot go on, so it ends now.
                await entry.Cancellation.CancelAsync();
            }
        }

        try
        {
            await Task.WhenAll(loops).WaitAsync(deadline);
        }
        catch (OperationCanceledException)
        {
            foreach (var entry in _runs.Values)
            {
                await entry.Cancellation.CancelAsync();
            }

            await Task.WhenAll(loops).WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ShutdownAsync(new CancellationToken(canceled: true));
        foreach (var key in _runs.Keys.ToList())
        {
            if (_runs.TryRemove(key, out var entry))
            {
                entry.Dispose();
            }
        }
    }

    /// <summary>Tells the host's lifecycle handlers of a stored lifecycle event of a run (design 08, section 3.6; STA-8; WP-4.3): in the run's
    /// order, with the event's own identifier. A handler that throws is tried again, twice, and then logged; it never stops the run.</summary>
    /// <param name="tenant">The run's tenant.</param>
    /// <param name="delivered">The event, as the host delivered it.</param>
    /// <param name="ct">Cancels the delivery.</param>
    /// <returns>A task that completes when every handler has been told.</returns>
    internal async ValueTask DeliverLifecycleAsync(TenantId tenant, RunHostEvent delivered, CancellationToken ct)
    {
        if (delivered.Sequence == 0 || RunLifecycleEvent.KindOf(delivered.Event) is not { } kind)
        {
            return;
        }

        var handlers = _handlers ??= [.. _services?.GetServices<IRunLifecycleHandler>() ?? []];
        var delivery = new RunLifecycleEvent(delivered.Event.Id, kind, tenant, delivered.Run, delivered.Event);
        foreach (var handler in handlers)
        {
            for (var attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    await handler.HandleAsync(attempt == 1 ? delivery : delivery with { Redelivered = true }, ct);
                    break;
                }
                catch (Exception failure) when (failure is not OperationCanceledException)
                {
                    _logger.LogWarning(failure, "The lifecycle handler {Handler} failed on {Delivery} ({Kind}), attempt {Attempt} of 3.", handler.GetType().Name, delivery.DeliveryId, kind, attempt);
                }
            }
        }
    }

    internal void Forget(InProcessRun entry)
    {
        if (_runs.TryRemove(new KeyValuePair<(TenantId, RunId), InProcessRun>((entry.Tenant, entry.Run), entry)))
        {
            entry.Dispose();
        }
    }

    // A run that is forgotten stops where it is and writes nothing more; its entry is disposed by its loop's end, or now when it has none.
    private static void Drop(InProcessRun entry)
    {
        entry.Erase();
        if (entry.Loop is not { IsCompleted: false })
        {
            entry.Dispose();
        }
    }

    private static async IAsyncEnumerable<RunHostEvent> ReadAsync(InProcessRun entry,
        (IReadOnlyList<RunHostEvent> Stored, (long First, long Last)? Gap, Channel<RunHostEvent>? Live) subscription, [EnumeratorCancellation] CancellationToken ct)
    {
        var (stored, gap, live) = subscription;
        try
        {
            if (gap is var (first, last))
            {
                var record = entry.Record;
                yield return new RunHostEvent(entry.Run, 0, entry.StatusAt, new EventsDroppedEvent
                {
                    Run = entry.Run,
                    RootRun = record?.RootRun ?? entry.Run,
                    ParentRun = record?.ParentRun,
                    Agent = record?.ActiveAgent ?? record?.AgentName ?? string.Empty,
                    At = entry.StatusAt,
                    FirstDropped = first,
                    LastDropped = last,
                });
            }

            var seen = 0L;
            foreach (var e in stored)
            {
                seen = e.Sequence;
                yield return e;
            }

            if (live is null)
            {
                yield break;
            }

            await foreach (var e in live.Reader.ReadAllAsync(ct))
            {
                if (e.Sequence == 0 || e.Sequence > seen)
                {
                    seen = Math.Max(seen, e.Sequence);
                    yield return e;
                }
            }
        }
        finally
        {
            if (live is not null)
            {
                entry.Unsubscribe(live);
            }
        }
    }

    private InProcessRun Find(TenantId tenant, RunId run) =>
        _runs.TryGetValue((tenant, run), out var entry) && entry.Started
            ? entry
            : throw new AgentException(AgentErrorCatalogue.Create(AgentErrorCodes.RunNotFound, $"The tenant '{tenant}' has no run '{run}' on this host."));

    // The run's loop: advance while the stepper says continue; park on a wait and a suspension; end on a finish, a cancellation, a shutdown, or a
    // failure of the host that persists.
    private async Task LoopAsync(InProcessRun entry)
    {
        var cursor = RunCursor.Start(entry.Tenant, entry.Run);
        var token = entry.Cancellation.Token;
        try
        {
            var record = entry.Record!;
            await StatusAsync(entry, RunStatus.Running, new RunStartedEvent
            {
                Run = entry.Run,
                RootRun = record.RootRun,
                ParentRun = record.ParentRun,
                Agent = record.ActiveAgent ?? record.AgentName,
                At = Time.GetUtcNow(),
                AgentVersion = record.AgentVersion,
                Session = record.Session,
            }, token);
            var attempts = 0;
            while (true)
            {
                if (entry.Erased)
                {
                    entry.Dispose();
                    return;
                }

                if (_stopping)
                {
                    await EndAsync(entry, Lost("The process stopped before the run's next step."));
                    return;
                }

                if (entry.SuspendRequested)
                {
                    await SuspendAsync(entry, requested: true, entry.SuspendReason, token);
                    continue;
                }

                StepOutcome outcome;
                try
                {
                    entry.InStep = true;
                    outcome = await _stepper.AdvanceAsync(cursor, entry, token);
                    attempts = 0;
                }
                catch (Exception e) when (e is not OperationCanceledException)
                {
                    // A failure of the host (a store that could not be reached, gateway.unavailable): the step is safe to advance again.
                    attempts++;
                    _logger.LogWarning(e, "Step {Step} of the run {Run} failed on attempt {Attempt} of {MaxAttempts}.", cursor.Step, entry.Run, attempts, Options.MaxAttempts);
                    if (attempts >= Options.MaxAttempts)
                    {
                        await EndAsync(entry, RunBudget.Failed(RunEndReason.HostFailed, AgentErrorCodes.HostRetriesExhausted,
                            $"Step {cursor.Step} failed {attempts} times; the host gave the run up."));
                        return;
                    }

                    if (!_stopping)
                    {
                        await Task.Delay(Options.RetryDelay * Math.Pow(2, attempts - 1), Time, token);
                    }

                    continue;
                }
                finally
                {
                    entry.InStep = false;
                    entry.Answers = [];
                }

                switch (outcome)
                {
                    case StepOutcome.Continue next:
                        cursor = next.Next;
                        break;
                    case StepOutcome.Wait wait:
                        entry.Answers = await ParkAsync(entry, wait.Requests, token);
                        cursor = wait.Resume;
                        break;
                    case StepOutcome.Suspend suspend:
                        await SuspendAsync(entry, requested: false, suspend.Reason, token);
                        cursor = suspend.Resume;
                        break;
                    case StepOutcome.Finished finished:
                        entry.End(finished.Completion, Time.GetUtcNow());
                        return;
                    default:
                        // Superseded: another segment holds the run; this host gives it up and writes nothing more.
                        entry.End(null, Time.GetUtcNow());
                        return;
                }
            }
        }
        catch (Exception) when (entry.Erased)
        {
            // Forgotten while it ran: nothing more is written for it.
            entry.Dispose();
        }
        catch (OperationCanceledException) when (entry.CancelRequested)
        {
            await EndAsync(entry, new RunCompletion
            {
                Status = RunStatus.Cancelled,
                Reason = RunEndReason.Cancelled,
                Error = AgentErrorCatalogue.Create(AgentErrorCodes.RunCancelled, entry.CancelReason is { } reason ? $"The run was cancelled: {reason}" : "The run was cancelled."),
            });
        }
        catch (OperationCanceledException) when (_stopping)
        {
            await EndAsync(entry, Lost("The process stopped while the run was in flight."));
        }
        catch (Exception e)
        {
            _logger.LogError(e, "The in-process host failed to drive the run {Run}.", entry.Run);
            await EndAsync(entry, RunBudget.Failed(RunEndReason.HostFailed, AgentErrorCodes.HostRetriesExhausted, "The host failed to drive the run."));
        }
    }

    private static RunCompletion Lost(string message) =>
        RunBudget.Failed(RunEndReason.HostFailed, AgentErrorCodes.HostLost, message + " The in-process host does not resume runs (design 08, section 2).");

    private async ValueTask<IReadOnlyList<RequestAnswer>> ParkAsync(InProcessRun entry, IReadOnlyList<PendingRequest> requests, CancellationToken token)
    {
        // The approver rules and the expiry of the park's approvals are the host's to enforce (WP-4.11); they are in place before the run takes
        // its first answer, so that no decision passes them.
        using var approvals = new InProcessApprovals(entry, requests, Time, _approvalOptions, _services, _logger);
        entry.Approvals = approvals;
        try
        {
            return await ParkCoreAsync(entry, requests, approvals, token);
        }
        finally
        {
            entry.Approvals = null;
        }
    }

    private async ValueTask<IReadOnlyList<RequestAnswer>> ParkCoreAsync(InProcessRun entry, IReadOnlyList<PendingRequest> requests, InProcessApprovals approvals, CancellationToken token)
    {
        var answered = entry.Park(requests);
        var record = entry.Record!;
        var agent = record.ActiveAgent ?? record.AgentName;
        var status = requests.Any(r => r.Kind == PendingRequestKind.Approval) ? RunStatus.WaitingForApproval : RunStatus.WaitingForInput;
        long sequence = 0;
        foreach (var request in requests)
        {
            RunEvent raised = request.Kind == PendingRequestKind.Approval
                ? new ApprovalRequestedEvent
                {
                    Run = entry.Run,
                    RootRun = record.RootRun,
                    ParentRun = record.ParentRun,
                    Agent = agent,
                    Step = request.Step,
                    At = Time.GetUtcNow(),
                    RequestId = request.RequestId,
                    CallId = request.CallId,
                    Tool = request.Tool,
                    Approvers = request.Approval?.Approvers.Assignees ?? [],
                    ExpiresAt = request.Approval?.ExpiresAt,
                }
                : new InputRequestedEvent
                {
                    Run = entry.Run,
                    RootRun = record.RootRun,
                    ParentRun = record.ParentRun,
                    Agent = agent,
                    Step = request.Step,
                    At = Time.GetUtcNow(),
                    RequestId = request.RequestId,
                    Question = request.Question,
                    ExpiresAt = request.ExpiresAt,
                };
            if (request.Approval is { } terms)
            {
                await approvals.AuditAsync(Audit.AuditActions.ApprovalRequested, request.RequestId, agent, Audit.AuditOutcomes.Succeeded,
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["subject"] = terms.Subject, ["rule"] = terms.Rule, ["tool"] = request.Tool ?? string.Empty }, token);
            }

            await entry.EmitAsync(raised, token);
            sequence = entry.LastSequence;
        }

        entry.SetStatus(status, Time.GetUtcNow());
        await ProjectAsync(entry, status, sequence);
        approvals.Arm(answer => entry.Answer(answer));
        StartInlineApprover(entry, requests, approvals, token);
        await answered.WaitAsync(token);
        var answers = entry.TakeAnswers();
        foreach (var answer in answers)
        {
            var step = requests.FirstOrDefault(r => string.Equals(r.RequestId, answer.RequestId, StringComparison.Ordinal))?.Step;
            RunEvent received = answer.Approval is { } approval
                ? new ApprovalDecidedEvent
                {
                    Run = entry.Run,
                    RootRun = record.RootRun,
                    ParentRun = record.ParentRun,
                    Agent = agent,
                    Step = step,
                    At = Time.GetUtcNow(),
                    RequestId = answer.RequestId,
                    Decision = approval.Decision,
                    DecidedBy = approval.DecidedBy,
                }
                : new InputReceivedEvent
                {
                    Run = entry.Run,
                    RootRun = record.RootRun,
                    ParentRun = record.ParentRun,
                    Agent = agent,
                    Step = step,
                    At = Time.GetUtcNow(),
                    RequestId = answer.RequestId,
                    AnsweredBy = answer.AnsweredBy,
                };
            if (answer.Approval is { } decided && approvals.Requests.Contains(answer.RequestId))
            {
                await approvals.AuditAsync(Audit.AuditActions.ApprovalDecision, answer.RequestId, decided.DecidedBy,
                    decided.Decision == ApprovalDecision.Approved ? Audit.AuditOutcomes.Succeeded : Audit.AuditOutcomes.Denied,
                    new Dictionary<string, string>(StringComparer.Ordinal) { ["decision"] = decided.Decision.ToString().ToLowerInvariant(), ["edited"] = (decided.EditedArguments is not null).ToString().ToLowerInvariant() }, token);
            }

            await entry.EmitAsync(received, token);
        }

        entry.SetStatus(RunStatus.Running, Time.GetUtcNow());
        await ProjectAsync(entry, RunStatus.Running, entry.LastSequence);
        return answers;
    }

    // An approver registered with UseInlineApprover decides each approval of the park as it is raised (WP-4.11): a test, a sample, or a host's
    // own policy code. It is given the full request from the journal; its decision goes through the approver rules like any other, and one it
    // does not give (null) leaves the request to a person.
    private void StartInlineApprover(InProcessRun entry, IReadOnlyList<PendingRequest> requests, InProcessApprovals approvals, CancellationToken runToken)
    {
        if (_services?.GetService<Approvals.InlineApprover>() is not { } inline || entry.Record is not { } record)
        {
            return;
        }

        var token = CancellationTokenSource.CreateLinkedTokenSource(runToken, approvals.Parked).Token;

        foreach (var request in requests.Where(r => r.Kind == PendingRequestKind.Approval && r.CallId is not null))
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    // A request of a child run that makes this run wait is read from the child's journal, with the child's record (WP-7.2).
                    var owner = request.Run is { } child && child != entry.Run ? await _store.GetAsync(entry.Tenant, child, token) : record;
                    var call = owner is null ? null : (await _journal.ReadAsync(entry.Tenant, owner.Id, request.Step, token)).Step?.Calls.FirstOrDefault(c => string.Equals(c.CallId, request.CallId, StringComparison.Ordinal));
                    if (call is null || Approvals.ApprovalRequests.Build(owner!, call, withContent: true) is not { } spec
                        || await inline.DecideAsync(spec, token) is not { } outcome)
                    {
                        return;
                    }

                    await AnswerAsync(entry.Tenant, entry.Run, new RequestAnswer(request.RequestId, outcome, null, outcome.DecidedBy, Time.GetUtcNow()), token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                    // The run stopped waiting.
                }
                catch (Exception exception)
                {
                    _logger.LogWarning(exception, "The inline approver did not decide the request {Request} of the run {Run}.", request.RequestId, entry.Run);
                }
            }, CancellationToken.None);
        }
    }

    // An operator's suspension (requested) or the step's. The signal is armed with the status, so a resume that comes while the suspension is
    // being emitted and projected still wakes the run.
    private async ValueTask SuspendAsync(InProcessRun entry, bool requested, string? reason, CancellationToken token)
    {
        var record = entry.Record!;
        var agent = record.ActiveAgent ?? record.AgentName;
        if (entry.BeginSuspension(requested, Time.GetUtcNow()) is not { } resumed)
        {
            return;
        }

        await StatusAsync(entry, RunStatus.Suspended, new RunSuspendedEvent
        {
            Run = entry.Run,
            RootRun = record.RootRun,
            ParentRun = record.ParentRun,
            Agent = agent,
            At = Time.GetUtcNow(),
            Status = RunStatus.Suspended,
            Reason = reason,
        }, token);
        await resumed.WaitAsync(token);
        await StatusAsync(entry, RunStatus.Running, new RunResumedEvent { Run = entry.Run, RootRun = record.RootRun, ParentRun = record.ParentRun, Agent = agent, At = Time.GetUtcNow() }, token);
    }

    private async ValueTask StatusAsync(InProcessRun entry, RunStatus status, RunEvent change, CancellationToken token)
    {
        await entry.EmitAsync(change, token);
        entry.SetStatus(status, change.At);
        await ProjectAsync(entry, status, entry.LastSequence);
    }

    // The run record follows the host (ADR-018); a projection that cannot be written leaves the record behind and the run going, since the host
    // is the authority.
    private async ValueTask ProjectAsync(InProcessRun entry, RunStatus status, long sequence)
    {
        try
        {
            await _store.ProjectAsync(entry.Tenant, entry.Run, new RunProjection { Status = status, Sequence = sequence, At = entry.StatusAt }, CancellationToken.None);
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogWarning(e, "The status {Status} of the run {Run} could not be projected onto its record.", status, entry.Run);
        }
    }

    // An end that no step wrote: the ender writes it once and emits the run's last event, and the host lets its readers go.
    private async ValueTask EndAsync(InProcessRun entry, RunCompletion completion)
    {
        var final = completion;
        try
        {
            var events = entry.Record is { } record ? new RunEventWriter(entry, record, Time) : null;
            final = (await new RunEnder(_store, _journal, Time) { Services = _services }.EndAsync(entry.Tenant, entry.Run, completion, events, CancellationToken.None)).Completion;
        }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            _logger.LogError(e, "The end of the run {Run} ({Reason}) could not be written.", entry.Run, completion.Reason);
        }

        entry.End(final, Time.GetUtcNow());
    }
}
