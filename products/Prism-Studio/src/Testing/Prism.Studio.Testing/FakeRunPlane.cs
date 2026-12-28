using System.Text.Json;

using Prism.Studio.Planes;

namespace Prism.Studio.Testing;

/// <summary>A workflow a <see cref="FakeRunPlane"/> runs: it completes with <see cref="Result"/> at once, or first waits at one approval step
/// when <see cref="ApprovalAssignees"/> is set.</summary>
/// <param name="Name">The workflow's name.</param>
/// <param name="Version">Its version.</param>
public sealed record FakeWorkflow(string Name, string Version)
{
    /// <summary>What it ends with.</summary>
    public JsonElement? Result { get; init; }

    /// <summary>Who may approve its step; null for a workflow without one.</summary>
    public IReadOnlyList<string>? ApprovalAssignees { get; init; }

    /// <summary>Events it records before it ends, as an instance's own events: a node's, a conversation variable's.</summary>
    public IReadOnlyList<(string Type, object Payload)> Events { get; init; } = [];

    /// <summary>How many must approve its step.</summary>
    public int RequiredApprovers { get; init; } = 1;

    /// <summary>A question its node <c>ask</c> asks before it ends; null for a workflow without one.</summary>
    public string? Question { get; init; }
}

/// <summary>A run plane in memory: instances of the workflows a test declares, started once by their run identifier, their events in order,
/// their approval steps, control, domain events and erasure. Prism AI Workflow demands a permission only to approve and to erase.</summary>
public sealed class FakeRunPlane(TimeProvider? time = null) : FakePlane, IRunPlane, IRunEventSubscriptions
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<(string Name, string Version), FakeWorkflow> _workflows = [];
    private readonly Dictionary<string, FakeInstance> _instances = new(StringComparer.Ordinal);
    private readonly List<(WorkspaceId Workspace, string Topic, string? CorrelationKey, JsonElement Payload)> _published = [];
    private readonly List<FakeSubscription> _subscriptions = [];

    private sealed class FakeSubscription(FakeRunPlane plane, WorkspaceId workspace, string filter, string group, Func<FlowDomainEvent, CancellationToken, ValueTask> handler)
        : IAsyncDisposable
    {
        public WorkspaceId Workspace { get; } = workspace;

        public string Filter { get; } = filter;

        public string Group { get; } = group;

        public Func<FlowDomainEvent, CancellationToken, ValueTask> Handler { get; } = handler;

        public ValueTask DisposeAsync()
        {
            lock (plane.Gate)
            {
                plane._subscriptions.Remove(this);
            }

            return ValueTask.CompletedTask;
        }
    }

    private sealed class FakeInstance(WorkspaceId workspace, FakeWorkflow workflow, RunId run)
    {
        public WorkspaceId Workspace { get; } = workspace;

        public FakeWorkflow Workflow { get; } = workflow;

        public RunId Run { get; } = run;

        public string Status { get; set; } = "Running";

        public DateTimeOffset CreatedAt { get; init; }

        public DateTimeOffset? CompletedAt { get; set; }

        public JsonElement? Context { get; init; }

        public List<ComponentEvent> Events { get; } = [];

        public List<PendingItem> Approvals { get; } = [];

        public HashSet<string> Decided { get; } = new(StringComparer.Ordinal);

        public List<PendingItem> Questions { get; } = [];

        public Dictionary<string, HashSet<string>> Approvers { get; } = new(StringComparer.Ordinal);
    }

    /// <inheritdoc />
    public override string Component => "prism-workflow";

    /// <summary>Whether erasing a tenant is refused while one of its instances has not ended, as Prism AI Workflow refuses it. Off by default.</summary>
    public bool RefusesRunningErasure { get; set; }

    /// <summary>The domain events published.</summary>
    public IReadOnlyList<(WorkspaceId Workspace, string Topic, string? CorrelationKey, JsonElement Payload)> Published
    {
        get
        {
            lock (Gate)
            {
                return [.. _published];
            }
        }
    }

    /// <summary>Declares a workflow that instances can start.</summary>
    public FakeRunPlane AddWorkflow(FakeWorkflow workflow)
    {
        ArgumentNullException.ThrowIfNull(workflow);
        lock (Gate)
        {
            _workflows[(workflow.Name, workflow.Version)] = workflow;
        }

        return this;
    }

    /// <inheritdoc />
    public ValueTask<FlowRunStarted> StartAsync(Principal by, FlowRunStart start, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(start);
        Enter(by, null);
        lock (Gate)
        {
            var duplicate = _instances.Values.FirstOrDefault(i => i.Workspace == by.Workspace && i.Run == start.Run);
            if (duplicate is not null)
            {
                return ValueTask.FromResult(new FlowRunStarted(Id(duplicate), Duplicate: true));
            }

            if (!_workflows.TryGetValue((start.Workflow, start.Version), out var workflow))
            {
                throw Refusal("workflow.unknown", $"There is no workflow '{start.Workflow}' version '{start.Version}'.", ErrorKind.NotFound);
            }

            var instance = new FakeInstance(by.Workspace, workflow, start.Run) { CreatedAt = _time.GetUtcNow(), Context = start.Context?.Clone() };
            var id = "inst_" + Guid.CreateVersion7(_time.GetUtcNow()).ToString("N");
            _instances[id] = instance;
            Emit(instance, "workflow.started", new { workflow = workflow.Name, version = workflow.Version, context = start.Context });
            if (workflow.ApprovalAssignees is { } assignees)
            {
                var approval = new PendingItem("apr_" + Guid.CreateVersion7(_time.GetUtcNow()).ToString("N"), PendingKind.StepApproval, start.Run, Component)
                {
                    NodeId = "approval",
                    Request = Json(new { instanceId = id }),
                    Assignees = assignees,
                    RaisedAt = _time.GetUtcNow(),
                    OnExpiry = "DeadStop",
                    RequiredApprovers = workflow.RequiredApprovers,
                };
                instance.Approvals.Add(approval);
                Emit(instance, "approval.requested", new { approvalId = approval.Id, assignees });
                instance.Status = "AwaitingApproval";
            }
            else if (workflow.Question is { } question)
            {
                Ask(instance, id, question);
            }
            else
            {
                Complete(instance);
            }

            return ValueTask.FromResult(new FlowRunStarted(id, Duplicate: false));
        }
    }

    private void Ask(FakeInstance instance, string id, string question)
    {
        var request = new PendingItem("req_" + Guid.CreateVersion7(_time.GetUtcNow()).ToString("N"), PendingKind.Question, instance.Run, Component)
        {
            NodeId = "ask",
            Request = Json(new { instanceId = id, prompt = question }),
            RaisedAt = _time.GetUtcNow(),
        };
        instance.Questions.Add(request);
        Emit(instance, "request.pending", new { requestId = request.Id, portId = "input:ask" });
        instance.Status = "AwaitingInput";
    }

    private string Id(FakeInstance instance) => _instances.First(i => ReferenceEquals(i.Value, instance)).Key;

    private void Emit(FakeInstance instance, string type, object payload) =>
        instance.Events.Add(new ComponentEvent(instance.Events.Count + 1, type, _time.GetUtcNow(), Json(payload)) { Run = instance.Run });

    private void Complete(FakeInstance instance)
    {
        foreach (var (type, payload) in instance.Workflow.Events)
        {
            Emit(instance, type, payload);
        }

        Emit(instance, "workflow.output", new { result = instance.Workflow.Result?.GetRawText() });
        instance.Status = "Completed";
        instance.CompletedAt = _time.GetUtcNow();
        Emit(instance, "workflow.terminated", new { status = "Completed" });
    }

    private FakeInstance? Find(Principal by, string instanceId) =>
        _instances.TryGetValue(instanceId, out var instance) && instance.Workspace == by.Workspace ? instance : null;

    private FakeInstance Require(Principal by, string instanceId) => Find(by, instanceId) ?? throw NotFound("instance");

    /// <inheritdoc />
    public ValueTask<FlowRunInfo?> GetAsync(Principal by, string instanceId, CancellationToken ct)
    {
        Enter(by, null);
        lock (Gate)
        {
            return ValueTask.FromResult(Find(by, instanceId) is { } instance
                ? new FlowRunInfo(instanceId, instance.Workflow.Name, instance.Workflow.Version, instance.Status)
                {
                    Result = instance.Status == "Completed" ? instance.Workflow.Result : null,
                    CreatedAt = instance.CreatedAt,
                    CompletedAt = instance.CompletedAt,
                    Context = instance.Context,
                }
                : null);
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ComponentEvent> ReadEventsAsync(Principal by, string instanceId, long afterSequence, bool follow,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        Enter(by, null);
        List<ComponentEvent> events;
        lock (Gate)
        {
            events = [.. Require(by, instanceId).Events.Where(e => e.Sequence > afterSequence)];
        }

        foreach (var item in events)
        {
            await Task.Yield();
            yield return item;
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PendingItem>> GetRequestsAsync(Principal by, string instanceId, CancellationToken ct)
    {
        Enter(by, null);
        lock (Gate)
        {
            var instance = Require(by, instanceId);
            return ValueTask.FromResult<IReadOnlyList<PendingItem>>([.. instance.Approvals, .. instance.Questions]);
        }
    }

    /// <inheritdoc />
    public ValueTask RespondAsync(Principal by, string instanceId, string requestId, JsonElement response, CancellationToken ct)
    {
        Enter(by, null);
        lock (Gate)
        {
            var instance = Require(by, instanceId);
            var request = instance.Questions.FirstOrDefault(q => q.Id == requestId) ?? throw NotFound("request");
            instance.Questions.Remove(request);
            Emit(instance, "request.answered", new { requestId, portId = "input:ask", actor = by.Subject, response });
            Complete(instance);
            return ValueTask.CompletedTask;
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PendingItem>> ListRequestsAsync(Principal by, ApprovalQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        Enter(by, null);
        lock (Gate)
        {
            return ValueTask.FromResult<IReadOnlyList<PendingItem>>([.. _instances.Values
                .Where(i => i.Workspace == by.Workspace && (query.Run is null || i.Run == query.Run))
                .SelectMany(i => i.Questions)
                .Take(query.Limit)]);
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PendingItem>> ListApprovalsAsync(Principal by, ApprovalQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        Enter(by, null);
        lock (Gate)
        {
            return ValueTask.FromResult<IReadOnlyList<PendingItem>>([.. _instances.Values
                .Where(i => i.Workspace == by.Workspace && (query.Run is null || i.Run == query.Run))
                .SelectMany(i => i.Approvals)
                .Where(p => query.Assignees is null || p.Assignees.Intersect(query.Assignees, StringComparer.Ordinal).Any())
                .Take(query.Limit)]);
        }
    }

    /// <inheritdoc />
    public ValueTask DecideAsync(Principal by, string approvalId, ApprovalDecision decision, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(decision);
        Enter(by, null);
        lock (Gate)
        {
            var instance = _instances.Values.FirstOrDefault(i => i.Workspace == by.Workspace && (i.Decided.Contains(approvalId) || i.Approvals.Any(a => a.Id == approvalId)))
                           ?? throw NotFound("approval");
            if (instance.Decided.Contains(approvalId))
            {
                throw new PlaneException(StudioErrors.Create(StudioErrors.InboxAlreadyDecided, "The approval has been decided."));
            }

            var approval = instance.Approvals.Single(a => a.Id == approvalId);
            // As Prism AI Workflow: an approval that names its assignees is theirs to decide; one that names no one needs the approver permission.
            if (EnforcePermissions && approval.Assignees.Count == 0 && !by.Permissions.Contains("prism.workflow.approve"))
            {
                Enter(by, "prism.workflow.approve");
            }

            if (!approval.Assignees.Any(a => a == by.Subject || (a.StartsWith("group:", StringComparison.Ordinal) && by.Groups.Contains(a[6..]))))
            {
                throw new PlaneException(StudioErrors.Create(StudioErrors.InboxNotAssigned, "The approval is not assigned to the decider."));
            }

            // As Prism AI Workflow: a step that needs several approvers waits for each, one decision per person; a rejection ends it at once.
            var approvers = instance.Approvers.TryGetValue(approvalId, out var seen) ? seen : instance.Approvers[approvalId] = new HashSet<string>(StringComparer.Ordinal);
            if (!approvers.Add(by.Subject))
            {
                throw new PlaneException(StudioErrors.Create(StudioErrors.InboxAlreadyDecided, "The approver has decided the approval already."));
            }

            if (decision.Verdict != ApprovalVerdict.Reject && approvers.Count < approval.RequiredApprovers)
            {
                Emit(instance, "approval.progressed", new { approvalId, decidedBy = by.Subject, approvals = approvers.Count });
                return ValueTask.CompletedTask;
            }

            instance.Approvals.Remove(approval);
            instance.Decided.Add(approvalId);
            Emit(instance, "approval.decided", new { approvalId, decision = decision.Verdict.ToString(), decidedBy = by.Subject });
            if (decision.Verdict == ApprovalVerdict.Reject)
            {
                instance.Status = "DeadStopped";
                instance.CompletedAt = _time.GetUtcNow();
                Emit(instance, "workflow.terminated", new { status = "DeadStopped", reason = "The approval was rejected." });
            }
            else
            {
                Complete(instance);
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask CancelAsync(Principal by, string instanceId, string? reason, CancellationToken ct) => Control(by, instanceId, "Cancelled", "instance.cancelled", reason);

    /// <inheritdoc />
    public ValueTask SuspendAsync(Principal by, string instanceId, string? reason, CancellationToken ct) => Control(by, instanceId, "Suspended", "instance.suspended", reason);

    /// <inheritdoc />
    public ValueTask ResumeAsync(Principal by, string instanceId, string? reason, CancellationToken ct) => Control(by, instanceId, "Running", "instance.resumed", reason);

    private ValueTask Control(Principal by, string instanceId, string status, string type, string? reason)
    {
        Enter(by, null);
        lock (Gate)
        {
            var instance = Require(by, instanceId);
            if (instance.Status is "Completed" or "Failed" or "DeadStopped" or "Cancelled")
            {
                throw Refusal("workflow.already_terminal", $"The instance is {instance.Status}.", ErrorKind.Conflict);
            }

            Emit(instance, type, new { reason });
            instance.Status = status;
            if (status == "Cancelled")
            {
                instance.Approvals.Clear();
                instance.CompletedAt = _time.GetUtcNow();
                Emit(instance, "workflow.terminated", new { status = "Cancelled", reason });
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<FlowRunStarted> RerunAsync(Principal by, string instanceId, bool fromLastCheckpoint, CancellationToken ct)
    {
        Enter(by, null);
        lock (Gate)
        {
            var instance = Require(by, instanceId);
            if (fromLastCheckpoint)
            {
                Emit(instance, "instance.rerun_requested", new { fromLastCheckpoint });
                Complete(instance);
                return ValueTask.FromResult(new FlowRunStarted(instanceId, Duplicate: false));
            }

            var rerun = new FakeInstance(by.Workspace, instance.Workflow, instance.Run) { CreatedAt = _time.GetUtcNow() };
            var id = "inst_" + Guid.CreateVersion7(_time.GetUtcNow()).ToString("N");
            _instances[id] = rerun;
            Emit(rerun, "workflow.started", new { rerunOf = instanceId });
            Complete(rerun);
            return ValueTask.FromResult(new FlowRunStarted(id, Duplicate: false));
        }
    }

    /// <inheritdoc />
    public async ValueTask PublishEventAsync(Principal by, string topic, string? correlationKey, JsonElement payload, CancellationToken ct)
    {
        Enter(by, null);
        lock (Gate)
        {
            _published.Add((by.Workspace, topic, correlationKey, payload.Clone()));
        }

        await DeliverAsync(by.Workspace, new FlowDomainEvent(Guid.CreateVersion7(_time.GetUtcNow()).ToString("N"), topic, payload.Clone())
        {
            CorrelationKey = correlationKey,
            OccurredAt = _time.GetUtcNow(),
        }, ct);
    }

    /// <summary>The subscriptions open now, by workspace, topic filter and group.</summary>
    public IReadOnlyList<(WorkspaceId Workspace, string Filter, string Group)> Subscriptions
    {
        get
        {
            lock (Gate)
            {
                return [.. _subscriptions.Select(s => (s.Workspace, s.Filter, s.Group))];
            }
        }
    }

    /// <inheritdoc />
    public ValueTask<IAsyncDisposable> SubscribeEventsAsync(Principal by, string topicFilter, string group, Func<FlowDomainEvent, CancellationToken, ValueTask> handler,
        CancellationToken ct)
    {
        Enter(by, null);
        var subscription = new FakeSubscription(this, by.Workspace, topicFilter, group, handler);
        lock (Gate)
        {
            _subscriptions.Add(subscription);
        }

        return ValueTask.FromResult<IAsyncDisposable>(subscription);
    }

    /// <summary>Delivers an event of a workspace to its subscriptions whose filter matches, one subscriber of each group, as a broker does; a test
    /// delivers the same event twice to stand for a redelivery. The number of handlers it reached.</summary>
    public async ValueTask<int> DeliverAsync(WorkspaceId workspace, FlowDomainEvent item, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(item);
        List<FakeSubscription> chosen;
        lock (Gate)
        {
            chosen = [.. _subscriptions.Where(s => s.Workspace == workspace && Matches(s.Filter, item.Topic)).GroupBy(s => s.Group, StringComparer.Ordinal).Select(g => g.First())];
        }

        foreach (var subscription in chosen)
        {
            await subscription.Handler(item, ct);
        }

        return chosen.Count;
    }

    /// <summary>Whether a topic matches a filter as Prism AI Workflow's patterns do: <c>*</c> one segment, <c>#</c> the rest.</summary>
    public static bool Matches(string filter, string topic)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(topic);
        var wanted = filter.Split('.');
        var parts = topic.Split('.');
        for (var i = 0; i < wanted.Length; i++)
        {
            if (wanted[i] == "#")
            {
                return true;
            }

            if (i >= parts.Length || (wanted[i] != "*" && !string.Equals(wanted[i], parts[i], StringComparison.Ordinal)))
            {
                return false;
            }
        }

        return wanted.Length == parts.Length;
    }

    /// <inheritdoc />
    public ValueTask<ErasureReport> EraseInstanceAsync(Principal by, string instanceId, CancellationToken ct)
    {
        Enter(by, "prism.workflow.erase");
        lock (Gate)
        {
            var instance = Require(by, instanceId);
            if (instance.Status is "Running")
            {
                throw Refusal("workflow.running", "The instance is running.", ErrorKind.Conflict);
            }

            _instances.Remove(instanceId);
            return ValueTask.FromResult(new ErasureReport(Component) { Removed = new Dictionary<string, long> { ["instances"] = 1, ["events"] = instance.Events.Count } });
        }
    }

    /// <inheritdoc />
    public ValueTask<ErasureReport> EraseTenantAsync(Principal by, CancellationToken ct)
    {
        Enter(by, "prism.workflow.erase-tenant");
        lock (Gate)
        {
            if (RefusesRunningErasure && _instances.Values.Any(i => i.Workspace == by.Workspace && i.Status is not ("Completed" or "Failed" or "Cancelled" or "DeadStopped")))
            {
                throw Refusal("instance.running", "An instance of the tenant has not ended: cancel it before erasing.", ErrorKind.Conflict);
            }

            var mine = _instances.Where(i => i.Value.Workspace == by.Workspace).Select(i => i.Key).ToList();
            foreach (var id in mine)
            {
                _instances.Remove(id);
            }

            return ValueTask.FromResult(new ErasureReport(Component) { Removed = new Dictionary<string, long> { ["instances"] = mine.Count } });
        }
    }
}
