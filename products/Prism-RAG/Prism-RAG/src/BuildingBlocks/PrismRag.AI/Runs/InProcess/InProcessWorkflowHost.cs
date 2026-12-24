using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using PrismRag.Abstractions.Agents;
using PrismRag.Abstractions.Operations;
using PrismRag.AI.Canvas;
using PrismRag.Infrastructure.Hosting;
using PrismRag.Infrastructure.Tenancy;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.AI.Runs.InProcess;

/// <summary>How one replica of the built-in workflow host behaves: the plugin's settings, under <c>PrismRag:Plugins:WorkflowHost:Options</c>.</summary>
public sealed record InProcessWorkflowHostOptions
{
    /// <summary>The name of the replica, unique among the replicas; the machine and the process unless set.</summary>
    public string? Replica { get; init; }

    /// <summary>How long a lease lasts without renewal; a replica renews it at a third of that, and looks for runs to take at half of it.</summary>
    public TimeSpan LeaseDuration { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>How often an observer reads again when no notification woke it. Real time, not the host's clock.</summary>
    public TimeSpan PollInterval { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>How many runs one look takes at most.</summary>
    public int SweepBatch { get; init; } = 20;

    /// <summary>
    /// The longest one execution segment may run, on the host's clock (design document 04, section 6.6): a run still
    /// executing then fails with <see cref="RunLimits.TimeLimitCode"/>. A suspension ends a segment, and a reply starts another.
    /// </summary>
    public TimeSpan SegmentTimeLimit { get; init; } = TimeSpan.FromMinutes(30);
}

/// <summary>
/// The built-in workflow host, <c>workflowhost.inprocess</c> (design document 04, sections 6.2 to 6.5 and 6.7), on the
/// platform's PostgreSQL. A run executes in this process through the framework's in-process runner, with a checkpoint
/// after every superstep in the registered checkpoint store. A replica holds a run under a lease in the run's row and
/// renews it on the host's clock; a replica with the <c>runs</c> role takes detached runs and runs whose lease ran
/// out, from their latest checkpoint. Events are stored with a gap-free sequence before anyone is told of them; a
/// replica that lost a run's lease stores nothing more of it. A request suspends the run and releases it; a reply on
/// any replica resumes it. The replicas wake one another through PostgreSQL notifications, and observers read again
/// at an interval besides. A replica whose process is asked to stop hands its runs over (<see cref="StopAsync"/>).
/// </summary>
internal sealed partial class InProcessWorkflowHost : IWorkflowHost, IAsyncDisposable
{
    private static readonly string[] _resting = ["suspended", "completed", "failed", "cancelled", "expired"];

    private readonly IServiceProvider _services;
    private readonly IServiceScopeFactory _scopes;
    private readonly SystemScope _system;
    private readonly RunSignals _signals;
    private readonly TimeProvider _clock;
    private readonly InProcessWorkflowHostOptions _options;
    private readonly ILogger _logger;
    private readonly CancellationTokenSource _lifetime = new();
    private readonly ConcurrentDictionary<Task, byte> _executions = new();
    private readonly ConcurrentDictionary<RunId, CancellationTokenSource> _segments = new();
    private readonly SemaphoreSlim _sweeping = new(1, 1);
    private volatile bool _killed;
    private volatile bool _stopping;
    private volatile bool _sweepAgain;

    public InProcessWorkflowHost(IServiceProvider services, IServiceScopeFactory scopes, SystemScope system, RunSignals signals, TimeProvider clock, InProcessWorkflowHostOptions options, ILogger<InProcessWorkflowHost>? logger = null)
    {
        _services = services;
        _scopes = scopes;
        _system = system;
        _signals = signals;
        _clock = clock;
        _options = options;
        _logger = logger ?? NullLogger<InProcessWorkflowHost>.Instance;
        Replica = options.Replica ?? DefaultReplica(clock);
        RunsRole = services.GetService<RoleGate>()?.IsEnabled(HostRoles.Runs) ?? false;
    }

    /// <inheritdoc />
    public WorkflowHostDescriptor Descriptor { get; } = new("workflowhost.inprocess");

    /// <summary>The name of the replica.</summary>
    public string Replica { get; }

    /// <summary>Whether the replica takes detached runs and runs whose replica died.</summary>
    public bool RunsRole { get; init; }

    /// <summary>How long a lease lasts.</summary>
    public TimeSpan LeaseDuration => _options.LeaseDuration;

    private IWorkflowSource Source => _services.GetService<IWorkflowSource>() ?? throw new InvalidOperationException("No IWorkflowSource is registered, so the workflow host cannot build a workflow.");

    private ICheckpointStore<JsonElement> Checkpoints => _services.GetRequiredService<ICheckpointStore<JsonElement>>();

    /// <inheritdoc />
    public async Task StartAsync(HostStartRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ThrowIfKilled();
        var interactive = request.Mode == HostStartMode.Interactive;
        var now = _clock.GetUtcNow();
        int started;
        using (WorkspaceScope.Begin(request.Workspace))
        {
            await using var scope = _scopes.CreateAsyncScope();
            var context = Context(scope);
            var kind = SnakeKind(request.Workflow.Kind);
            var status = interactive ? "running" : "queued";
            var state = interactive ? "running" : "pending";
            var owner = interactive ? Replica : null;
            DateTimeOffset? until = interactive ? now + _options.LeaseDuration : null;
            DateTimeOffset? startedAt = interactive ? now : null;
            var inputs = request.Input.GetRawText();

            // A start of a run the host has started already changes nothing.
            started = await context.Database.ExecuteSqlAsync(
                $"""
                INSERT INTO runs (id, workspace_id, kind, definition_ref, definition_hash, status, inputs, step_count, cancel_requested, created_at, started_at, host_state, lease_owner, lease_until)
                VALUES ({request.Run.Value}, {request.Workspace.Value}, {kind}, {request.Workflow.DefinitionId}, {request.Workflow.VersionHash}, {status}, {inputs}::jsonb, 0, false, {now}, {startedAt}, {state}, {owner}, {until})
                ON CONFLICT (id) DO UPDATE SET host_state = EXCLUDED.host_state, lease_owner = EXCLUDED.lease_owner, lease_until = EXCLUDED.lease_until
                WHERE runs.host_state IS NULL
                """,
                cancellationToken).ConfigureAwait(false);
            if (started > 0 && !interactive)
            {
                await RunChannel.SendAsync(context, RunChannel.Pending, cancellationToken).ConfigureAwait(false);
            }
        }

        if (started == 0)
        {
            return;
        }

        if (interactive)
        {
            Launch(request.Run, request.Workspace);
        }
        else if (RunsRole)
        {
            RequestSweep();
        }
    }

    /// <inheritdoc />
    public async Task ReplyAsync(RunId run, WorkspaceId workspace, HostReply reply, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(reply);
        ThrowIfKilled();
        var resumed = false;
        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = _scopes.CreateAsyncScope();
            var context = Context(scope);
            var now = _clock.GetUtcNow();
            var answer = reply.Payload.GetRawText();
            await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var answered = await context.Database.ExecuteSqlAsync(
                $"""
                UPDATE pending_requests p SET answered_at = {now}, answer = {answer}::jsonb
                FROM runs r
                WHERE p.run_id = {run.Value} AND p.workspace_id = {workspace.Value} AND p.request_id = {reply.RequestId} AND p.answered_at IS NULL
                  AND r.id = p.run_id AND r.host_state = 'suspended'
                """,
                cancellationToken).ConfigureAwait(false);
            if (answered > 0 && !await context.PendingRequests.AnyAsync(row => row.RunId == run && row.AnsweredAt == null, cancellationToken).ConfigureAwait(false))
            {
                var until = now + _options.LeaseDuration;
                resumed = await context.Database.ExecuteSqlAsync(
                    $"UPDATE runs SET host_state = 'running', lease_owner = {Replica}, lease_until = {until} WHERE id = {run.Value} AND workspace_id = {workspace.Value} AND host_state = 'suspended' AND lease_owner IS NULL",
                    cancellationToken).ConfigureAwait(false) > 0;
            }

            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        }

        if (resumed)
        {
            Launch(run, workspace);
        }
    }

    /// <inheritdoc />
    public async Task CancelAsync(RunId run, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        ThrowIfKilled();
        HostRunState? rested = null;
        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = _scopes.CreateAsyncScope();
            var context = Context(scope);

            // A run no replica holds ends here and now; a held one is stopped by its holder.
            var ended = await context.Database.ExecuteSqlAsync(
                $"UPDATE runs SET host_state = 'cancelled', cancel_requested = true WHERE id = {run.Value} AND workspace_id = {workspace.Value} AND lease_owner IS NULL AND host_state IN ('pending', 'suspended')",
                cancellationToken).ConfigureAwait(false);
            if (ended > 0)
            {
                await context.Database.ExecuteSqlAsync($"DELETE FROM pending_requests WHERE run_id = {run.Value} AND workspace_id = {workspace.Value} AND answered_at IS NULL", cancellationToken).ConfigureAwait(false);
                await RunEventStore.AppendAsync(context, run, workspace, new HostEventData(HostEventKinds.RunCancelled, null, HostEventMapping.Empty), holder: null, _clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                _signals.Pulse(run);
                rested = await StateAsync(context, run, cancellationToken).ConfigureAwait(false);
            }
            else if (await context.Database.ExecuteSqlAsync(
                         $"UPDATE runs SET cancel_requested = true WHERE id = {run.Value} AND workspace_id = {workspace.Value} AND host_state IN ('pending', 'running')",
                         cancellationToken).ConfigureAwait(false) > 0)
            {
                await RunChannel.SendAsync(context, RunChannel.Cancel(run), cancellationToken).ConfigureAwait(false);
            }
        }

        if (_segments.TryGetValue(run, out var segment))
        {
            await segment.CancelAsync().ConfigureAwait(false);
        }

        if (rested is not null)
        {
            await NotifyAsync(rested).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task ExpireAsync(RunId run, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        ThrowIfKilled();
        HostRunState? rested = null;
        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = _scopes.CreateAsyncScope();
            var context = Context(scope);

            // Only a run that still waits: a reply that came first has resumed it, and it is no longer suspended.
            var ended = await context.Database.ExecuteSqlAsync(
                $"UPDATE runs SET host_state = 'expired' WHERE id = {run.Value} AND workspace_id = {workspace.Value} AND lease_owner IS NULL AND host_state = 'suspended'",
                cancellationToken).ConfigureAwait(false);
            if (ended > 0)
            {
                await context.Database.ExecuteSqlAsync($"DELETE FROM pending_requests WHERE run_id = {run.Value} AND workspace_id = {workspace.Value} AND answered_at IS NULL", cancellationToken).ConfigureAwait(false);
                await RunEventStore.AppendAsync(context, run, workspace, new HostEventData(HostEventKinds.RunExpired, null, HostEventMapping.Empty), holder: null, _clock.GetUtcNow(), cancellationToken).ConfigureAwait(false);
                await RunChannel.SendAsync(context, RunChannel.Changed(run), cancellationToken).ConfigureAwait(false);
                _signals.Pulse(run);
                rested = await StateAsync(context, run, cancellationToken).ConfigureAwait(false);
            }
        }

        if (rested is not null)
        {
            await NotifyAsync(rested).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<HostEvent> ObserveAsync(RunId run, WorkspaceId workspace, long afterSequence, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        ThrowIfKilled();
        var after = afterSequence;
        while (true)
        {
            var wake = _signals.NextAsync(run, cancellationToken);
            RunRow? row;
            List<HostEvent> batch;
            using (WorkspaceScope.Begin(workspace))
            {
                await using var scope = _scopes.CreateAsyncScope();
                var context = Context(scope);

                // The state before the events: once a run is seen resting and released, its closing event is stored.
                row = await RowAsync(context, run, cancellationToken).ConfigureAwait(false);
                if (row is null)
                {
                    yield break;
                }

                batch = await RunEventStore.ReadAsync(context, run, after, cancellationToken).ConfigureAwait(false);
            }

            foreach (var hostEvent in batch)
            {
                yield return hostEvent;
                after = hostEvent.Sequence;
            }

            if (batch.Count == 0 && row.IsResting)
            {
                yield break;
            }

            if (batch.Count == 0)
            {
                await Task.WhenAny(wake, Task.Delay(_options.PollInterval, cancellationToken)).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
        }
    }

    /// <inheritdoc />
    public async Task<HostRunState?> GetStateAsync(RunId run, WorkspaceId workspace, CancellationToken cancellationToken)
    {
        ThrowIfKilled();
        using (WorkspaceScope.Begin(workspace))
        {
            await using var scope = _scopes.CreateAsyncScope();
            return await StateAsync(Context(scope), run, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<HealthReport> CheckHealthAsync(CancellationToken cancellationToken)
    {
        if (_killed)
        {
            return new HealthReport(HealthState.Unhealthy, "The replica was stopped.");
        }

        try
        {
            await using var scope = _scopes.CreateAsyncScope();
            await Context(scope).Database.ExecuteSqlRawAsync("SELECT 1", cancellationToken).ConfigureAwait(false);
            return new HealthReport(HealthState.Healthy);
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            return new HealthReport(HealthState.Unhealthy, $"The run store cannot be reached: {exception.Message}");
        }
    }

    /// <summary>
    /// Takes detached runs and runs whose lease ran out, and executes them here. Only on a replica with the <c>runs</c>
    /// role; a look that is asked for while one is under way is made after it.
    /// </summary>
    public async Task SweepAsync(CancellationToken cancellationToken)
    {
        if (_killed || _stopping || !RunsRole)
        {
            return;
        }

        if (!await _sweeping.WaitAsync(0, cancellationToken).ConfigureAwait(false))
        {
            _sweepAgain = true;
            return;
        }

        try
        {
            do
            {
                _sweepAgain = false;
                foreach (var (run, workspace) in await ClaimAsync(cancellationToken).ConfigureAwait(false))
                {
                    Launch(run, workspace);
                }
            }
            while (_sweepAgain && !_killed && !_stopping);
        }
        finally
        {
            _sweeping.Release();
        }
    }

    /// <summary>What the replicas say to one another, as the listener hears it.</summary>
    public void OnNotification(string payload)
    {
        switch (RunChannel.Parse(payload))
        {
            case ('e', { } run):
                _signals.Pulse(run);
                break;
            case ('c', { } run) when _segments.TryGetValue(run, out var segment):
                segment.Cancel();
                break;
            case ('p', _):
                RequestSweep();
                break;
        }
    }

    /// <summary>
    /// Stands for a process that dies: executions stop where they are, the replica renews no lease and releases none,
    /// stores nothing more, and answers no more calls. A replica with the <c>runs</c> role takes its runs over when their
    /// leases run out.
    /// </summary>
    internal void Kill()
    {
        if (_killed)
        {
            return;
        }

        _killed = true;
        _lifetime.Cancel();
    }

    /// <summary>
    /// Stops the replica as its process is asked to stop, before the process's services are disposed (NFR-AVAIL-005;
    /// design document 07, section 9): it takes no more runs, stops its executions, which rest at their last checkpoint,
    /// waits for them to end for as long as the token allows, and then releases the leases of the runs it held and tells
    /// the other replicas, so that one with the <c>runs</c> role carries them on at once rather than when the leases run
    /// out. Nothing an execution meets once the stop has begun fails its run: a call whose client is being disposed fails
    /// for the stop. The replica answers no more calls afterwards. Found by WP-10.4, whose removed workers went on
    /// executing until their services were disposed under them, and failed the documents they held.
    /// </summary>
    internal async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_killed || _stopping)
        {
            return;
        }

        _stopping = true;
        await _lifetime.CancelAsync().ConfigureAwait(false);
        try
        {
            await IdleAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // The host's shutdown window ran out: the runs are handed over all the same, and what still executes stores nothing.
        }

        try
        {
            using (_system.Begin("workflow host: hand over the runs of a stopping replica"))
            {
                await using var scope = _scopes.CreateAsyncScope();
                var context = Context(scope);
                var now = _clock.GetUtcNow();
                var released = await context.Database.ExecuteSqlAsync(
                    $"UPDATE runs SET lease_until = {now} WHERE lease_owner = {Replica} AND host_state = 'running'",
                    CancellationToken.None).ConfigureAwait(false);
                if (released > 0)
                {
                    await RunChannel.SendAsync(context, RunChannel.Pending, CancellationToken.None).ConfigureAwait(false);
                }

                LogHandedOver(_logger, Replica, released);
            }
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or TimeoutException)
        {
            // The leases run out instead, and the runs are taken over then.
            LogHandOverFailed(_logger, Replica, exception);
        }
        finally
        {
            _killed = true;
        }
    }

    /// <summary>Waits until every execution this replica began has ended.</summary>
    internal Task IdleAsync(CancellationToken cancellationToken) => Task.WhenAll(_executions.Keys).WaitAsync(cancellationToken);

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (!_killed)
        {
            Kill();
        }

        try
        {
            await IdleAsync(CancellationToken.None).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // An execution stopped by the kill.
        }

        _lifetime.Dispose();
        _sweeping.Dispose();
    }

    private static string DefaultReplica(TimeProvider clock)
    {
        var name = $"{Environment.ProcessId}/{new IdFactory(clock).NewGuid():N}";
        var machine = Environment.MachineName;
        return (machine.Length > 150 ? machine[..150] : machine) + "/" + name;
    }

    private static AiRuntimeDbContext Context(AsyncServiceScope scope) => scope.ServiceProvider.GetRequiredService<AiRuntimeDbContext>();

    private static string SnakeKind(RunKind kind) => PrismRag.Infrastructure.Persistence.SnakeCase.Of(kind.ToString());

    private void ThrowIfKilled() => ObjectDisposedException.ThrowIf(_killed, this);

    private void RequestSweep()
    {
        if (RunsRole && !_killed && !_stopping)
        {
            _ = Task.Run(() => SweepAsync(_lifetime.Token));
        }
    }

    private async Task<List<(RunId Run, WorkspaceId Workspace)>> ClaimAsync(CancellationToken cancellationToken)
    {
        var claimed = new List<(RunId, WorkspaceId)>();
        using (_system.Begin("workflow host: detached runs and runs whose replica died"))
        {
            await using var scope = _scopes.CreateAsyncScope();
            var context = Context(scope);
            var now = _clock.GetUtcNow();
            var candidates = await context.Runs.AsNoTracking().AcrossWorkspaces()
                .Where(row => (row.HostState == "pending" && row.LeaseOwner == null) || (row.HostState == "running" && row.LeaseUntil <= now))
                .OrderBy(row => row.CreatedAt)
                .Select(row => new { row.Id, row.WorkspaceId })
                .Take(_options.SweepBatch)
                .ToListAsync(cancellationToken).ConfigureAwait(false);
            foreach (var candidate in candidates)
            {
                var until = now + _options.LeaseDuration;
                var taken = await context.Database.ExecuteSqlAsync(
                    $"""
                    UPDATE runs SET lease_owner = {Replica}, lease_until = {until}, host_state = 'running', started_at = coalesce(started_at, {now})
                    WHERE id = {candidate.Id.Value}
                      AND ((host_state = 'pending' AND lease_owner IS NULL) OR (host_state = 'running' AND lease_until <= {now}))
                    """,
                    cancellationToken).ConfigureAwait(false);
                if (taken > 0)
                {
                    claimed.Add((candidate.Id, candidate.WorkspaceId));
                }
            }
        }

        return claimed;
    }

    private void Launch(RunId run, WorkspaceId workspace)
    {
        // A stopping replica executes nothing more: the stop hands the run over with the others it holds.
        if (_stopping)
        {
            return;
        }

        var execution = Task.Run(() => ExecuteAsync(run, workspace));
        _executions[execution] = 0;
        _ = execution.ContinueWith(done => _executions.TryRemove(done, out _), TaskScheduler.Default);
    }

    private async Task ExecuteAsync(RunId run, WorkspaceId workspace)
    {
        using var workspaceScope = WorkspaceScope.Begin(workspace);
        // Disposed only once the renewals that may cancel it have ended.
        using var timeLimit = new CancellationTokenSource(_options.SegmentTimeLimit, _clock);
        var segment = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token, timeLimit.Token);
        var renewing = Task.CompletedTask;
        var renewals = new Lock();
        _segments[run] = segment;
        var lost = false;
        var interrupted = false;
        HostRunStatus? outcome = null;
        HostEventData? closing = null;
        try
        {
            RunRow row;
            bool resume;
            await using (var scope = _scopes.CreateAsyncScope())
            {
                var context = Context(scope);
                row = (await RowAsync(context, run, segment.Token).ConfigureAwait(false))!;
                resume = await RunEventStore.LastSequenceAsync(context, run, segment.Token).ConfigureAwait(false) > 0;
            }

            // A cancel that came between the claim and this point ends the run before it runs.
            if (row.CancelRequested)
            {
                (outcome, closing) = (HostRunStatus.Cancelled, new HostEventData(HostEventKinds.RunCancelled, null, HostEventMapping.Empty));
            }
            else
            {
                var renewal = _clock.CreateTimer(
                    _ =>
                    {
                        lock (renewals)
                        {
                            renewing = renewing.ContinueWith(_ => RenewAsync(run, workspace, () => lost = true), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default).Unwrap();
                        }
                    },
                    null,
                    _options.LeaseDuration / 3,
                    _options.LeaseDuration / 3);
                await using (renewal.ConfigureAwait(false))
                {
                    // The segment continues the trace of what started the run, on whichever replica executes it.
                    using var activity = RunMetrics.Source.StartActivity($"run {SnakeKind(row.Kind)}", System.Diagnostics.ActivityKind.Internal, row.TraceParent);
                    activity?.SetTag("prismrag.run.id", run.ToString());
                    activity?.SetTag("prismrag.run.resumed", resume);
                    var failed = await RunSegmentAsync(run, workspace, row, resume, segment.Token).ConfigureAwait(false);
                    var (cancelled, pending) = await AfterSegmentAsync(run, segment.Token).ConfigureAwait(false);
                    (outcome, closing) = cancelled ? (HostRunStatus.Cancelled, new HostEventData(HostEventKinds.RunCancelled, null, HostEventMapping.Empty))
                        : failed ? (HostRunStatus.Failed, null)
                        : pending ? (HostRunStatus.Suspended, new HostEventData(HostEventKinds.RunSuspended, null, HostEventMapping.Empty))
                        : (HostRunStatus.Completed, (HostEventData?)null);
                }
            }
        }
        catch (OperationCanceledException) when (_killed || _stopping || lost)
        {
            // The replica died, is stopping or lost the run; the replica that has it now carries on.
            interrupted = true;
        }
        catch (OperationCanceledException) when (timeLimit.IsCancellationRequested)
        {
            var message = $"The run executed for longer than {_options.SegmentTimeLimit} without coming to rest.";
            (outcome, closing) = (HostRunStatus.Failed, new HostEventData(HostEventKinds.RunFailed, null, JsonSerializer.SerializeToElement(new { message, code = RunLimits.TimeLimitCode })));
        }
        catch (OperationCanceledException)
        {
            (outcome, closing) = (HostRunStatus.Cancelled, new HostEventData(HostEventKinds.RunCancelled, null, HostEventMapping.Empty));
        }
        catch (Exception exception) when (_stopping)
        {
            // What a workflow meets once its replica is stopping, such as a client being disposed, fails for the stop:
            // the run is handed over from its last checkpoint.
            LogInterruptedByStop(_logger, run, exception);
            interrupted = true;
        }
#pragma warning disable CA1031 // A host turns whatever a workflow throws into a failed run; the event carries the reason.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogFailed(_logger, run, exception);
            (outcome, closing) = (HostRunStatus.Failed, new HostEventData(HostEventKinds.RunFailed, null, JsonSerializer.SerializeToElement(new { message = exception.Message, type = exception.GetType().Name })));
        }
        finally
        {
            _segments.TryRemove(run, out _);
            Task last;
            lock (renewals)
            {
                last = renewing;
            }

            await last.ConfigureAwait(false);
            segment.Dispose();
        }

        if (_killed || lost || interrupted || outcome is not { } status)
        {
            return;
        }

        var rested = await RestAsync(run, status, closing).ConfigureAwait(false);
        if (rested is not null)
        {
            await NotifyAsync(rested).ConfigureAwait(false);
        }
    }

    // Runs the workflow from the start or from the latest checkpoint until it ends or waits for a request without an
    // answer. Returns true when it failed.
    private async Task<bool> RunSegmentAsync(RunId run, WorkspaceId workspace, RunRow row, bool resume, CancellationToken cancellationToken)
    {
        var workflow = await Source.BuildAsync(new WorkflowRef(row.DefinitionRef, row.DefinitionHash, row.Kind), run, workspace, cancellationToken).ConfigureAwait(false);
        var store = Checkpoints;
        var checkpoint = resume ? await PostgresCheckpointStore.LatestAsync(store, run, cancellationToken).ConfigureAwait(false) : null;
        var environment = InProcessExecution.Lockstep.WithCheckpointing(CheckpointManager.CreateJson(store));
        if (resume)
        {
            await AppendAsync(run, workspace, new HostEventData(HostEventKinds.RunResumed, null, HostEventMapping.Empty), cancellationToken).ConfigureAwait(false);
        }

        var input = RunEventStore.Parse(row.Inputs);
        var streaming = checkpoint is null
            ? await environment.RunStreamingAsync(workflow, input, run.ToString(), cancellationToken).ConfigureAwait(false)
            : await environment.ResumeStreamingAsync(workflow, checkpoint, cancellationToken).ConfigureAwait(false);
        await using (streaming.ConfigureAwait(false))
        {
            var failed = false;
            var failure = false;
            bool answered;
            do
            {
                answered = false;
                await foreach (var workflowEvent in streaming.WatchStreamAsync(blockOnPendingRequest: false, cancellationToken).ConfigureAwait(false))
                {
                    switch (workflowEvent)
                    {
                        case WorkflowStartedEvent when resume:
                            break;
                        case RequestInfoEvent request when await AnswerAsync(run, request.Request.RequestId, cancellationToken).ConfigureAwait(false) is { } answer:
                            await streaming.SendResponseAsync(request.Request.CreateResponse(answer)).ConfigureAwait(false);
                            answered = true;
                            break;
                        case RequestInfoEvent request:
                            await AskAsync(run, workspace, request.Request, cancellationToken).ConfigureAwait(false);
                            break;
                        default:
                            var data = HostEventMapping.Map(workflowEvent);
                            failed |= data.Kind is HostEventKinds.ExecutorFailed or HostEventKinds.RunFailed;
                            failure |= data.Kind == HostEventKinds.RunFailed;
                            await AppendAsync(run, workspace, data, cancellationToken).ConfigureAwait(false);
                            break;
                    }
                }
            }
            while (answered && !failed);

            if (failed && !failure)
            {
                await AppendAsync(run, workspace, new HostEventData(HostEventKinds.RunFailed, null, HostEventMapping.Empty), cancellationToken).ConfigureAwait(false);
            }

            return failed;
        }
    }

    private async Task<(bool Cancelled, bool Pending)> AfterSegmentAsync(RunId run, CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var context = Context(scope);
        var cancelled = await context.Runs.Where(row => row.Id == run).Select(row => row.CancelRequested).SingleAsync(cancellationToken).ConfigureAwait(false);
        var pending = await context.PendingRequests.AnyAsync(row => row.RunId == run && row.AnsweredAt == null, cancellationToken).ConfigureAwait(false);
        return (cancelled, pending);
    }

    private async Task<JsonElement?> AnswerAsync(RunId run, string requestId, CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var answer = await Context(scope).PendingRequests.AsNoTracking()
            .Where(row => row.RunId == run && row.RequestId == requestId && row.AnsweredAt != null)
            .Select(row => row.Answer)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);
        return answer is null ? null : RunEventStore.Parse(answer);
    }

    private async Task AskAsync(RunId run, WorkspaceId workspace, ExternalRequest request, CancellationToken cancellationToken)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var context = Context(scope);
        var payload = HostEventMapping.RequestData(request).GetRawText();
        var portId = request.PortInfo.PortId;
        var kind = portId.StartsWith(RunEventProjector.ApprovalPortPrefix, StringComparison.Ordinal) ? "approval" : "input";
        var now = _clock.GetUtcNow();
        var added = await context.Database.ExecuteSqlAsync(
            $"""
            INSERT INTO pending_requests (workspace_id, run_id, request_id, port_id, kind, payload, created_at)
            SELECT {workspace.Value}, {run.Value}, {request.RequestId}, {portId}, {kind}, {payload}::jsonb, {now}
            WHERE EXISTS (SELECT 1 FROM runs WHERE id = {run.Value} AND lease_owner = {Replica})
            ON CONFLICT DO NOTHING
            """,
            cancellationToken).ConfigureAwait(false);
        if (added > 0)
        {
            await AppendAsync(run, workspace, new HostEventData(HostEventKinds.Request, null, HostEventMapping.RequestPayload(request)), cancellationToken).ConfigureAwait(false);
        }
    }

    // Stores an event while this replica holds the run.
    private async Task AppendAsync(RunId run, WorkspaceId workspace, HostEventData data, CancellationToken cancellationToken)
    {
        // A stopping replica stores nothing more of a run it hands over, such as the failure of a call the stop broke.
        if (_killed || _stopping)
        {
            throw new OperationCanceledException("The replica was stopped.");
        }

        await using var scope = _scopes.CreateAsyncScope();
        if (await RunEventStore.AppendAsync(Context(scope), run, workspace, data, Replica, _clock.GetUtcNow(), cancellationToken).ConfigureAwait(false) is null)
        {
            throw new OperationCanceledException($"The replica {Replica} no longer holds the run {run}.");
        }

        _signals.Pulse(run);
    }

    // Stores the closing event, then brings the run to rest and releases it; nothing when another replica has it now.
    private async Task<HostRunState?> RestAsync(RunId run, HostRunStatus status, HostEventData? closing)
    {
        await using var scope = _scopes.CreateAsyncScope();
        var context = Context(scope);
        var workspace = WorkspaceScope.CurrentWorkspace!.Value;
        if (closing is not null
            && await RunEventStore.AppendAsync(context, run, workspace, closing, Replica, _clock.GetUtcNow(), CancellationToken.None).ConfigureAwait(false) is null)
        {
            return null;
        }

        var state = status switch
        {
            HostRunStatus.Suspended => "suspended",
            HostRunStatus.Completed => "completed",
            HostRunStatus.Failed => "failed",
            HostRunStatus.Cancelled => "cancelled",
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, "A run rests suspended, completed, failed or cancelled."),
        };
        var released = await context.Database.ExecuteSqlAsync(
            $"UPDATE runs SET host_state = {state}, lease_owner = NULL, lease_until = NULL WHERE id = {run.Value} AND lease_owner = {Replica}",
            CancellationToken.None).ConfigureAwait(false);

        // A run that completes has no closing event, so its observers elsewhere learn of the rest from this.
        await RunChannel.SendAsync(context, RunChannel.Changed(run), CancellationToken.None).ConfigureAwait(false);
        _signals.Pulse(run);
        return released > 0 ? await StateAsync(context, run, CancellationToken.None).ConfigureAwait(false) : null;
    }

    private async Task RenewAsync(RunId run, WorkspaceId workspace, Action lost)
    {
        if (_killed)
        {
            return;
        }

        try
        {
            using (WorkspaceScope.Begin(workspace))
            {
                await using var scope = _scopes.CreateAsyncScope();
                var context = Context(scope);
                var until = _clock.GetUtcNow() + _options.LeaseDuration;
                var renewed = await context.Database.ExecuteSqlAsync(
                    $"UPDATE runs SET lease_until = {until} WHERE id = {run.Value} AND lease_owner = {Replica}",
                    _lifetime.Token).ConfigureAwait(false);
                var cancel = renewed > 0 && await context.Runs.Where(row => row.Id == run).Select(row => row.CancelRequested).SingleAsync(_lifetime.Token).ConfigureAwait(false);
                if (renewed == 0)
                {
                    lost();
                }

                if ((renewed == 0 || cancel) && _segments.TryGetValue(run, out var segment))
                {
                    await segment.CancelAsync().ConfigureAwait(false);
                }
            }
        }
        catch (Exception exception) when (exception is NpgsqlException or InvalidOperationException or OperationCanceledException or ObjectDisposedException)
        {
            // The next renewal tries again; a lease that runs out meanwhile is lost, and the run is carried on elsewhere.
            LogRenewalFailed(_logger, run, exception);
        }
    }

    private async Task NotifyAsync(HostRunState state)
    {
        try
        {
            if (_services.GetService<IHostRunObserver>() is not { } observer)
            {
                return;
            }

            using (WorkspaceScope.Begin(state.Workspace))
            {
                await observer.OnRestingAsync(state, CancellationToken.None).ConfigureAwait(false);
            }
        }
#pragma warning disable CA1031 // The run is at rest whatever the observer does with it; its failure is logged.
        catch (Exception exception)
#pragma warning restore CA1031
        {
            LogObserverFailed(_logger, state.Run, exception);
        }
    }

    private static async Task<HostRunState?> StateAsync(AiRuntimeDbContext context, RunId run, CancellationToken cancellationToken)
    {
        if (await RowAsync(context, run, cancellationToken).ConfigureAwait(false) is not { } row)
        {
            return null;
        }

        var last = await RunEventStore.LastSequenceAsync(context, run, cancellationToken).ConfigureAwait(false);
        var pending = await context.PendingRequests.AsNoTracking()
            .Where(request => request.RunId == run && request.AnsweredAt == null)
            .OrderBy(request => request.CreatedAt)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return new HostRunState(run, row.WorkspaceId, row.Status, last, [.. pending.Select(request => new HostPendingRequest(request.RequestId, request.PortId, RunEventStore.Parse(request.Payload)))]);
    }

    private static async Task<RunRow?> RowAsync(AiRuntimeDbContext context, RunId run, CancellationToken cancellationToken) =>
        await context.Runs.AsNoTracking()
            .Where(row => row.Id == run)
            .Select(row => new RunRow(row.WorkspaceId, row.Kind, row.DefinitionRef, row.DefinitionHash, row.Inputs, row.HostState, row.LeaseOwner, row.CancelRequested, row.TraceParent))
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false);

    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "The run {Run} failed")]
    private static partial void LogFailed(ILogger logger, RunId run, Exception exception);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "The lease of the run {Run} could not be renewed")]
    private static partial void LogRenewalFailed(ILogger logger, RunId run, Exception exception);

    [LoggerMessage(EventId = 3, Level = LogLevel.Error, Message = "The observer failed when the run {Run} came to rest")]
    private static partial void LogObserverFailed(ILogger logger, RunId run, Exception exception);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "The run {Run} was interrupted by the replica's stop; it is handed over from its last checkpoint")]
    private static partial void LogInterruptedByStop(ILogger logger, RunId run, Exception exception);

    [LoggerMessage(EventId = 5, Level = LogLevel.Information, Message = "The replica {Replica} stopped and handed {Runs} run(s) over")]
    private static partial void LogHandedOver(ILogger logger, string replica, int runs);

    [LoggerMessage(EventId = 6, Level = LogLevel.Warning, Message = "The replica {Replica} stopped but could not hand its runs over; they are taken over when their leases run out")]
    private static partial void LogHandOverFailed(ILogger logger, string replica, Exception exception);

    // The columns of a run the host reads.
    private sealed record RunRow(WorkspaceId WorkspaceId, RunKind Kind, string DefinitionRef, string DefinitionHash, string Inputs, string? HostState, string? LeaseOwner, bool CancelRequested, string? TraceParent = null)
    {
        public bool IsResting => LeaseOwner is null && HostState is not null && _resting.Contains(HostState);

        public HostRunStatus Status => HostState switch
        {
            "running" => HostRunStatus.Running,
            "suspended" => HostRunStatus.Suspended,
            "completed" => HostRunStatus.Completed,
            "failed" => HostRunStatus.Failed,
            "cancelled" => HostRunStatus.Cancelled,
            "expired" => HostRunStatus.Expired,
            _ => HostRunStatus.Pending,
        };
    }
}
