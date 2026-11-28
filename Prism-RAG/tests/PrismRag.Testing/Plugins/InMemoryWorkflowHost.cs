using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Extensions.DependencyInjection;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Operations;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Testing.Plugins;

/// <summary>
/// What the replicas of the in-memory workflow host share, standing for the store of a real host: the runs with their
/// events, pending requests, leases and last checkpoints, the checkpoints themselves, and the replicas that are alive.
/// </summary>
public sealed class InMemoryWorkflowHostState
{
    internal Lock Gate { get; } = new();

    internal Dictionary<RunId, HostedRun> Runs { get; } = [];

    internal List<InMemoryWorkflowHost> Replicas { get; } = [];

    /// <summary>The checkpoints, when the container registers no checkpoint store of its own.</summary>
    public InMemoryCheckpointStore Checkpoints { get; } = new();

    /// <summary>The replica that holds a run, or null when none does; for a kit case that a suspended run is held by no process.</summary>
    public string? HolderOf(RunId run)
    {
        lock (Gate)
        {
            return Runs.TryGetValue(run, out var hosted) ? hosted.LeaseOwner : null;
        }
    }
}

/// <summary>One run as the in-memory host keeps it. Guarded by <see cref="InMemoryWorkflowHostState.Gate"/>.</summary>
internal sealed class HostedRun(HostStartRequest request)
{
    public RunId Id { get; } = request.Run;

    public WorkspaceId Workspace { get; } = request.Workspace;

    public WorkflowRef Workflow { get; } = request.Workflow;

    public JsonElement Input { get; } = request.Input.Clone();

    public HostRunStatus Status { get; set; } = HostRunStatus.Pending;

    public List<HostEvent> Events { get; } = [];

    public List<HostPendingRequest> Pending { get; } = [];

    public Dictionary<string, JsonElement> Answers { get; } = new(StringComparer.Ordinal);

    public string? LeaseOwner { get; set; }

    public DateTimeOffset LeaseUntil { get; set; }

    public CheckpointInfo? Checkpoint { get; set; }

    public bool HasStarted { get; set; }

    public bool CancelRequested { get; set; }

    public CancellationTokenSource? Segment { get; set; }

    public TaskCompletionSource Changed { get; private set; } = NewSignal();

    public HostRunState State() => new(Id, Workspace, Status, Events.Count, [.. Pending]);

    // Wakes every observer; called under the gate after each change.
    public void Signal()
    {
        var changed = Changed;
        Changed = NewSignal();
        changed.TrySetResult();
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
}

/// <summary>A checkpoint store in memory, shared by the replicas of a test.</summary>
public sealed class InMemoryCheckpointStore : ICheckpointStore<JsonElement>
{
    private readonly ConcurrentDictionary<(string Session, string Checkpoint), (JsonElement Value, CheckpointInfo? Parent)> _checkpoints = new();
    private long _sequence;

    /// <summary>The number of checkpoints stored.</summary>
    public int Count => _checkpoints.Count;

    /// <inheritdoc />
    public ValueTask<CheckpointInfo> CreateCheckpointAsync(string sessionId, JsonElement value, CheckpointInfo? parent = null)
    {
        var info = new CheckpointInfo(sessionId, $"checkpoint-{Interlocked.Increment(ref _sequence):D8}");
        _checkpoints[(sessionId, info.CheckpointId)] = (value.Clone(), parent);
        return new(info);
    }

    /// <inheritdoc />
    public ValueTask<JsonElement> RetrieveCheckpointAsync(string sessionId, CheckpointInfo key)
    {
        ArgumentNullException.ThrowIfNull(key);
        return _checkpoints.TryGetValue((sessionId, key.CheckpointId), out var entry)
            ? new(entry.Value)
            : throw new KeyNotFoundException($"There is no checkpoint '{key.CheckpointId}' for session '{sessionId}'.");
    }

    /// <inheritdoc />
    public ValueTask<IEnumerable<CheckpointInfo>> RetrieveIndexAsync(string sessionId, CheckpointInfo? withParent = null) =>
        new(_checkpoints
            .Where(pair => pair.Key.Session == sessionId && (withParent is null || pair.Value.Parent?.CheckpointId == withParent.CheckpointId))
            .Select(pair => new CheckpointInfo(pair.Key.Session, pair.Key.Checkpoint))
            .OrderBy(info => info.CheckpointId, StringComparer.Ordinal)
            .ToList());
}

/// <summary>How one replica of the in-memory workflow host behaves.</summary>
public sealed record InMemoryWorkflowHostOptions
{
    /// <summary>The name of the replica.</summary>
    public string Replica { get; init; } = "replica";

    /// <summary>True when the replica has the <c>runs</c> role: it picks up detached runs and takes over runs whose replica died.</summary>
    public bool RunsRole { get; init; } = true;

    /// <summary>How long a lease lasts without renewal; a replica renews it at a third of that.</summary>
    public TimeSpan LeaseDuration { get; init; } = TimeSpan.FromSeconds(30);
}

/// <summary>
/// A complete workflow host in memory (provider key <c>memory</c>, plugin <c>testing.memory</c>), on the time of the
/// host's clock. Runs execute through the framework's in-process runner with checkpoints after every superstep. A run is
/// held by one replica under a lease the replica renews; a replica with the <c>runs</c> role picks up detached runs and
/// takes over a run whose lease ran out, from its last checkpoint. A request suspends the run and releases it; a reply on
/// any replica resumes it. Several instances on one <see cref="InMemoryWorkflowHostState"/> stand for several replicas,
/// and <see cref="Kill"/> stands for a replica that dies.
/// </summary>
public sealed class InMemoryWorkflowHost : IWorkflowHost, IAsyncDisposable
{
    private readonly InMemoryWorkflowHostState _state;
    private readonly Func<IWorkflowSource> _source;
    private readonly Func<IHostRunObserver?> _observer;
    private readonly ICheckpointStore<JsonElement> _checkpoints;
    private readonly TimeProvider _clock;
    private readonly InMemoryWorkflowHostOptions _options;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ConcurrentDictionary<Task, byte> _executions = new();
    private readonly ITimer? _sweep;
    private volatile bool _killed;

    /// <summary>The host as the in-memory plugin registers it: its source, observer and checkpoint store come from the container.</summary>
    public InMemoryWorkflowHost(InMemoryWorkflowHostState state, IServiceProvider services, TimeProvider clock)
        : this(
            state,
            () => services.GetService<IWorkflowSource>() ?? throw new InvalidOperationException("No IWorkflowSource is registered, so the in-memory workflow host cannot build a workflow."),
            () => services.GetService<IHostRunObserver>(),
            services.GetService<ICheckpointStore<JsonElement>>() ?? state.Checkpoints,
            clock,
            new InMemoryWorkflowHostOptions())
    {
    }

    private InMemoryWorkflowHost(InMemoryWorkflowHostState state, Func<IWorkflowSource> source, Func<IHostRunObserver?> observer, ICheckpointStore<JsonElement> checkpoints, TimeProvider clock, InMemoryWorkflowHostOptions options)
    {
        _state = state;
        _source = source;
        _observer = observer;
        _checkpoints = checkpoints;
        _clock = clock;
        _options = options;
        lock (_state.Gate)
        {
            _state.Replicas.Add(this);
        }

        if (options.RunsRole)
        {
            var period = options.LeaseDuration / 2;
            _sweep = clock.CreateTimer(_ => Sweep(), null, period, period);
        }
    }

    /// <summary>A replica on shared state, for a test that makes several.</summary>
    public static InMemoryWorkflowHost Create(InMemoryWorkflowHostState state, IWorkflowSource source, IHostRunObserver? observer, TimeProvider clock, InMemoryWorkflowHostOptions? options = null, ICheckpointStore<JsonElement>? checkpoints = null)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(clock);
        return new InMemoryWorkflowHost(state, () => source, () => observer, checkpoints ?? state.Checkpoints, clock, options ?? new InMemoryWorkflowHostOptions());
    }

    /// <inheritdoc />
    public WorkflowHostDescriptor Descriptor { get; } = new("workflowhost.memory");

    /// <summary>The name of the replica.</summary>
    public string Replica => _options.Replica;

    /// <inheritdoc />
    public Task StartAsync(HostStartRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ThrowIfKilled();
        HostedRun run;
        lock (_state.Gate)
        {
            if (_state.Runs.ContainsKey(request.Run))
            {
                return Task.CompletedTask;
            }

            run = new HostedRun(request);
            _state.Runs[request.Run] = run;
            if (request.Mode == HostStartMode.Interactive)
            {
                Acquire(run);
            }
        }

        if (request.Mode == HostStartMode.Interactive)
        {
            Launch(run);
        }
        else
        {
            foreach (var replica in Alive().Where(replica => replica._options.RunsRole))
            {
                replica.Sweep();
            }
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task ReplyAsync(RunId run, WorkspaceId workspace, HostReply reply, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ThrowIfKilled();
        HostedRun? resumed = null;
        lock (_state.Gate)
        {
            var hosted = Find(run, workspace);
            var index = hosted is { Status: HostRunStatus.Suspended } ? hosted.Pending.FindIndex(pending => pending.RequestId == reply.RequestId) : -1;
            if (hosted is null || index < 0)
            {
                return Task.CompletedTask;
            }

            hosted.Pending.RemoveAt(index);
            hosted.Answers[reply.RequestId] = reply.Payload.Clone();
            if (hosted.Pending.Count == 0)
            {
                hosted.Status = HostRunStatus.Pending;
                Acquire(hosted);
                resumed = hosted;
            }

            hosted.Signal();
        }

        if (resumed is not null)
        {
            Launch(resumed);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public async Task CancelAsync(RunId run, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        ThrowIfKilled();
        CancellationTokenSource? segment = null;
        HostRunState? rested = null;
        lock (_state.Gate)
        {
            switch (Find(run, workspace))
            {
                case { Status: HostRunStatus.Running } hosted:
                    hosted.CancelRequested = true;
                    segment = hosted.Segment;
                    break;
                case { Status: HostRunStatus.Pending or HostRunStatus.Suspended } hosted when hosted.LeaseOwner is null:
                    hosted.CancelRequested = true;
                    hosted.Pending.Clear();
                    Rest(hosted, HostRunStatus.Cancelled, HostEventKinds.RunCancelled);
                    rested = hosted.State();
                    break;
                case { Status: HostRunStatus.Pending } hosted:
                    hosted.CancelRequested = true;
                    break;
            }
        }

        if (segment is not null)
        {
            await segment.CancelAsync().ConfigureAwait(false);
        }

        if (rested is not null)
        {
            await NotifyAsync(rested).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<HostEvent> ObserveAsync(RunId run, WorkspaceId workspace, long afterSequence, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ThrowIfKilled();
        var after = afterSequence;
        while (true)
        {
            List<HostEvent> batch;
            bool resting;
            Task changed;
            lock (_state.Gate)
            {
                if (Find(run, workspace) is not { } hosted)
                {
                    yield break;
                }

                batch = [.. hosted.Events.Where(hostEvent => hostEvent.Sequence > after)];
                resting = hosted.State().IsResting && hosted.LeaseOwner is null;
                changed = hosted.Changed.Task;
            }

            foreach (var hostEvent in batch)
            {
                yield return hostEvent;
                after = hostEvent.Sequence;
            }

            if (resting && batch.Count == 0)
            {
                yield break;
            }

            if (batch.Count == 0)
            {
                await changed.WaitAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <inheritdoc />
    public Task<HostRunState?> GetStateAsync(RunId run, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        ThrowIfKilled();
        lock (_state.Gate)
        {
            return Task.FromResult(Find(run, workspace)?.State());
        }
    }

    /// <inheritdoc />
    public Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken) =>
        Task.FromResult(_killed ? new HealthReport(HealthState.Unhealthy, "The replica was killed.") : new HealthReport(HealthState.Healthy));

    /// <summary>
    /// Stands for a replica that dies: its executions stop where they are, it renews no lease and releases none, and it
    /// answers no more calls. Another replica with the <c>runs</c> role takes its runs over when their leases run out.
    /// </summary>
    public void Kill()
    {
        _killed = true;
        _sweep?.Dispose();
        lock (_state.Gate)
        {
            _state.Replicas.Remove(this);
        }

        _lifetime.Cancel();
    }

    /// <summary>Waits until every execution this replica began has ended; for a test that checks what a replica left.</summary>
    public Task IdleAsync() => Task.WhenAll(_executions.Keys);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (!_killed)
        {
            Kill();
        }

        try
        {
            await IdleAsync().ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // An execution stopped by the kill.
        }

        _lifetime.Dispose();
    }

    private List<InMemoryWorkflowHost> Alive()
    {
        lock (_state.Gate)
        {
            return [.. _state.Replicas];
        }
    }

    private HostedRun? Find(RunId run, WorkspaceId workspace) =>
        _state.Runs.TryGetValue(run, out var hosted) && hosted.Workspace == workspace ? hosted : null;

    private void ThrowIfKilled() => ObjectDisposedException.ThrowIf(_killed, this);

    // Takes the lease of a run for this replica. Called under the gate.
    private void Acquire(HostedRun run)
    {
        run.LeaseOwner = _options.Replica;
        run.LeaseUntil = _clock.GetUtcNow() + _options.LeaseDuration;
        run.Status = HostRunStatus.Running;
    }

    // Picks up detached runs and runs whose replica died.
    private void Sweep()
    {
        if (_killed)
        {
            return;
        }

        var claimed = new List<HostedRun>();
        lock (_state.Gate)
        {
            var now = _clock.GetUtcNow();
            foreach (var run in _state.Runs.Values)
            {
                var detached = run.Status == HostRunStatus.Pending && run.LeaseOwner is null;
                var orphaned = run.Status == HostRunStatus.Running && run.LeaseOwner is not null && run.LeaseUntil <= now;
                if (detached || orphaned)
                {
                    Acquire(run);
                    claimed.Add(run);
                }
            }
        }

        foreach (var run in claimed)
        {
            Launch(run);
        }
    }

    private void Launch(HostedRun run)
    {
        var execution = Task.Run(() => ExecuteAsync(run));
        _executions[execution] = 0;
        _ = execution.ContinueWith(done => _executions.TryRemove(done, out _), TaskScheduler.Default);
    }

    private async Task ExecuteAsync(HostedRun run)
    {
        using var segment = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token);
        CheckpointInfo? checkpoint;
        bool resume;
        HostRunState? cancelledBeforeStart = null;
        lock (_state.Gate)
        {
            // A cancel that came between the claim and this point ends the run before it runs.
            if (run.CancelRequested)
            {
                run.LeaseOwner = null;
                Rest(run, HostRunStatus.Cancelled, HostEventKinds.RunCancelled);
                cancelledBeforeStart = run.State();
            }

            run.Segment = segment;
            checkpoint = run.Checkpoint;
            resume = run.HasStarted;
            run.HasStarted = true;
        }

        if (cancelledBeforeStart is not null)
        {
            await NotifyAsync(cancelledBeforeStart).ConfigureAwait(false);
            return;
        }

        var renewal = _clock.CreateTimer(_ => Renew(run), null, _options.LeaseDuration / 3, _options.LeaseDuration / 3);
        HostRunStatus? outcome = null;
        string? closing = null;
        JsonElement closingPayload = default;
        try
        {
            var failed = await RunSegmentAsync(run, checkpoint, resume, segment.Token).ConfigureAwait(false);
            lock (_state.Gate)
            {
                (outcome, closing) = run.CancelRequested ? (HostRunStatus.Cancelled, HostEventKinds.RunCancelled)
                    : failed ? (HostRunStatus.Failed, null)
                    : run.Pending.Count > 0 ? (HostRunStatus.Suspended, HostEventKinds.RunSuspended)
                    : (HostRunStatus.Completed, (string?)null);
            }
        }
        catch (OperationCanceledException) when (_killed)
        {
            // The replica died; another takes the run over when its lease runs out.
        }
        catch (OperationCanceledException) when (run.CancelRequested)
        {
            (outcome, closing) = (HostRunStatus.Cancelled, HostEventKinds.RunCancelled);
        }
#pragma warning disable CA1031 // A host turns whatever a workflow throws into a failed run; the event carries the reason.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            (outcome, closing, closingPayload) = (HostRunStatus.Failed, HostEventKinds.RunFailed, JsonSerializer.SerializeToElement(new { message = exception.Message }));
        }
        finally
        {
            await renewal.DisposeAsync().ConfigureAwait(false);
        }

        if (_killed || outcome is not { } status)
        {
            return;
        }

        HostRunState rested;
        lock (_state.Gate)
        {
            run.Segment = null;
            run.LeaseOwner = null;
            Rest(run, status, closing, closingPayload);
            rested = run.State();
        }

        await NotifyAsync(rested).ConfigureAwait(false);
    }

    // Runs the workflow from the start or from a checkpoint until it ends or waits for a request without an answer.
    // Returns true when it failed.
    private async Task<bool> RunSegmentAsync(HostedRun run, CheckpointInfo? checkpoint, bool resume, CancellationToken cancellationToken)
    {
        var workflow = await _source().BuildAsync(run.Workflow, run.Workspace, cancellationToken).ConfigureAwait(false);
        var environment = InProcessExecution.Lockstep.WithCheckpointing(CheckpointManager.CreateJson(_checkpoints));
        if (resume)
        {
            Append(run, HostEventKinds.RunResumed, null, default);
        }

        var streaming = checkpoint is null
            ? await environment.RunStreamingAsync(workflow, run.Input, run.Id.ToString(), cancellationToken).ConfigureAwait(false)
            : await environment.ResumeStreamingAsync(workflow, checkpoint, cancellationToken).ConfigureAwait(false);
        await using (streaming.ConfigureAwait(false))
        {
            var failed = false;
            bool answered;
            do
            {
                answered = false;
                await foreach (var workflowEvent in streaming.WatchStreamAsync(blockOnPendingRequest: false, cancellationToken).ConfigureAwait(false))
                {
                    switch (workflowEvent)
                    {
                        case WorkflowStartedEvent when checkpoint is null && !resume:
                            Append(run, HostEventKinds.RunStarted, null, Payload(workflowEvent.Data));
                            break;
                        case WorkflowStartedEvent:
                            break;
                        case SuperStepCompletedEvent completed:
                            lock (_state.Gate)
                            {
                                run.Checkpoint = completed.CompletionInfo?.Checkpoint ?? run.Checkpoint;
                            }

                            Append(run, HostEventKinds.SuperstepCompleted, null, default);
                            break;
                        case SuperStepStartedEvent:
                            Append(run, HostEventKinds.SuperstepStarted, null, default);
                            break;
                        case RequestInfoEvent request when Answer(run, request.Request.RequestId) is { } answer:
                            await streaming.SendResponseAsync(request.Request.CreateResponse(answer)).ConfigureAwait(false);
                            answered = true;
                            break;
                        case RequestInfoEvent request:
                            Ask(run, request.Request);
                            break;
                        case ExecutorFailedEvent executorFailed:
                            failed = true;
                            Append(run, HostEventKinds.ExecutorFailed, executorFailed.ExecutorId, Payload(executorFailed.Data));
                            break;
                        case WorkflowErrorEvent error:
                            failed = true;
                            Append(run, HostEventKinds.RunFailed, null, Payload(error.Data));
                            break;
                        case ExecutorInvokedEvent invoked:
                            Append(run, HostEventKinds.ExecutorInvoked, invoked.ExecutorId, default);
                            break;
                        case ExecutorCompletedEvent executorCompleted:
                            Append(run, HostEventKinds.ExecutorCompleted, executorCompleted.ExecutorId, default);
                            break;
                        case AgentResponseUpdateEvent update:
                            Append(run, HostEventKinds.AgentUpdate, update.ExecutorId, Payload(update.Data));
                            break;
                        case WorkflowOutputEvent output:
                            Append(run, HostEventKinds.RunOutput, null, Payload(output.Data));
                            break;
                        default:
                            Append(run, HostEventKinds.Custom, (workflowEvent as ExecutorEvent)?.ExecutorId, JsonSerializer.SerializeToElement(new { type = workflowEvent.GetType().FullName, data = Payload(workflowEvent.Data) }));
                            break;
                    }
                }
            }
            while (answered && !failed);

            if (failed && !HasEvent(run, HostEventKinds.RunFailed))
            {
                Append(run, HostEventKinds.RunFailed, null, default);
            }

            return failed;
        }
    }

    private JsonElement? Answer(HostedRun run, string requestId)
    {
        lock (_state.Gate)
        {
            return run.Answers.TryGetValue(requestId, out var answer) ? answer : null;
        }
    }

    private void Ask(HostedRun run, ExternalRequest request)
    {
        lock (_state.Gate)
        {
            if (_killed || run.Pending.Exists(pending => pending.RequestId == request.RequestId))
            {
                return;
            }

            var data = request.TryGetDataAs<JsonElement>(out var value) ? value.Clone() : Payload(request.Data);
            var portId = request.PortInfo.PortId;
            run.Pending.Add(new HostPendingRequest(request.RequestId, portId, data));
            AppendLocked(run, HostEventKinds.Request, null, JsonSerializer.SerializeToElement(new { requestId = request.RequestId, portId, data }));
        }
    }

    private bool HasEvent(HostedRun run, string kind)
    {
        lock (_state.Gate)
        {
            return run.Events.Exists(hostEvent => hostEvent.Kind == kind);
        }
    }

    private void Renew(HostedRun run)
    {
        lock (_state.Gate)
        {
            if (!_killed && run.LeaseOwner == _options.Replica)
            {
                run.LeaseUntil = _clock.GetUtcNow() + _options.LeaseDuration;
            }
        }
    }

    private void Append(HostedRun run, string kind, string? executorId, JsonElement payload)
    {
        lock (_state.Gate)
        {
            if (!_killed)
            {
                AppendLocked(run, kind, executorId, payload);
            }
        }
    }

    // Stores the event with the next sequence, then wakes the observers. Called under the gate.
    private void AppendLocked(HostedRun run, string kind, string? executorId, JsonElement payload)
    {
        run.Events.Add(new HostEvent(run.Id, run.Events.Count + 1, _clock.GetUtcNow(), kind, executorId, payload.ValueKind == JsonValueKind.Undefined ? _empty : payload));
        run.Signal();
    }

    // Brings a run to rest with its closing event. Called under the gate.
    private void Rest(HostedRun run, HostRunStatus status, string? closing, JsonElement payload = default)
    {
        run.Status = status;
        if (closing is not null)
        {
            AppendLocked(run, closing, null, payload);
        }

        run.Signal();
    }

    private async Task NotifyAsync(HostRunState state)
    {
        if (_observer() is { } observer)
        {
            await observer.OnRestingAsync(state, CancellationToken.None).ConfigureAwait(false);
        }
    }

    private static readonly JsonElement _empty = JsonSerializer.SerializeToElement(new { });

    // An event's data as JSON; what cannot be written as JSON is kept as its text.
    private static JsonElement Payload(object? data)
    {
        if (data is null)
        {
            return _empty;
        }

        object value = data is PortableValue portable
            ? portable.Is<JsonElement>(out var portableElement) ? portableElement : portable.As<object>() ?? string.Empty
            : data;
        try
        {
            return value is JsonElement element ? element.Clone() : JsonSerializer.SerializeToElement(value, value.GetType());
        }
        catch (NotSupportedException)
        {
            return JsonSerializer.SerializeToElement(value.ToString());
        }
        catch (InvalidOperationException)
        {
            return JsonSerializer.SerializeToElement(value.ToString());
        }
    }
}
