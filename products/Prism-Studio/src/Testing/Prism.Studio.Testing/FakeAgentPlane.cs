using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Prism.Studio.Planes;

namespace Prism.Studio.Testing;

/// <summary>An agent a <see cref="FakeAgentPlane"/> runs: it answers <see cref="Output"/> at once, or first asks for one approval of its tool
/// when <see cref="ApprovalAssignees"/> is set, or one answer when <see cref="Question"/> is set.</summary>
/// <param name="Name">The agent's name.</param>
/// <param name="Version">Its version.</param>
public sealed record FakeAgent(string Name, string Version)
{
    /// <summary>What it answers.</summary>
    public string Output { get; init; } = "done";

    /// <summary>Who may approve its tool call; null for an agent that asks for no approval.</summary>
    public IReadOnlyList<string>? ApprovalAssignees { get; init; }

    /// <summary>The question it asks first; null for none.</summary>
    public string? Question { get; init; }

    /// <summary>The text it streams as transient deltas before it completes (T9.5); none by default.</summary>
    public IReadOnlyList<string> Deltas { get; init; } = [];

    /// <summary>The prompt tokens its run reports when it completes (T9.5); with <see cref="OutputTokens"/>, none when both are 0.</summary>
    public long InputTokens { get; init; }

    /// <summary>The completion tokens its run reports when it completes (T9.5).</summary>
    public long OutputTokens { get; init; }
}

/// <summary>An agent plane in memory: tenants and their settings with versions, runs of the agents a test declares, their events in order,
/// approvals with Prism-Agents' assignee rules, the audit chains and the deletions as operations. Its permissions are Prism-Agents'.</summary>
public sealed class FakeAgentPlane(TimeProvider? time = null) : FakePlane, IAgentPlane
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly Dictionary<WorkspaceId, Versioned<AgentTenantSettings>> _tenants = [];
    private readonly Dictionary<(string Name, string Version), FakeAgent> _agents = [];
    private readonly Dictionary<(WorkspaceId Workspace, RunId Run), FakeRun> _runs = [];
    private readonly Dictionary<(WorkspaceId Workspace, RunId Run), AgentRunRecord> _records = [];
    private readonly Dictionary<string, List<AuditRecordView>> _audit = new(StringComparer.Ordinal);
    private readonly List<OperationRef> _operations = [];
    private readonly HashSet<WorkspaceId> _suspended = [];
    private readonly HashSet<WorkspaceId> _deleting = [];

    private sealed class FakeRun(FakeAgent agent, string session)
    {
        public FakeAgent Agent { get; } = agent;

        public string Session { get; } = session;

        public string Status { get; set; } = "Running";

        public DateTimeOffset StatusAt { get; set; }

        public List<ComponentEvent> Events { get; } = [];

        public List<PendingItem> Pending { get; } = [];

        public AgentRunStart Start { get; init; } = null!;
    }

    /// <inheritdoc />
    public override string Component => "prism-agents";

    /// <summary>The isolation the fake sandbox gives; null for a deployment without a sandbox, where its members are <c>studio.plane.unsupported</c>.</summary>
    public string? SandboxIsolation { get; set; }

    /// <summary>The operations the deletions started.</summary>
    public IReadOnlyList<OperationRef> Operations
    {
        get
        {
            lock (Gate)
            {
                return [.. _operations];
            }
        }
    }

    /// <summary>The starts a run was given, by run.</summary>
    public AgentRunStart? StartOf(WorkspaceId workspace, RunId run)
    {
        lock (Gate)
        {
            return _runs.GetValueOrDefault((workspace, run))?.Start;
        }
    }

    /// <summary>Declares an agent that runs can start.</summary>
    public FakeAgentPlane AddAgent(FakeAgent agent)
    {
        ArgumentNullException.ThrowIfNull(agent);
        lock (Gate)
        {
            _agents[(agent.Name, agent.Version)] = agent;
        }

        return this;
    }

    /// <inheritdoc />
    public ValueTask EnsureTenantAsync(Principal by, CancellationToken ct)
    {
        Enter(by, "tenants.manage");
        lock (Gate)
        {
            _tenants.TryAdd(by.Workspace, new Versioned<AgentTenantSettings>(new AgentTenantSettings(), 1));
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<Versioned<AgentTenantSettings>> GetTenantSettingsAsync(Principal by, CancellationToken ct)
    {
        Enter(by, "settings.read");
        lock (Gate)
        {
            return ValueTask.FromResult(_tenants.GetValueOrDefault(by.Workspace) ?? new Versioned<AgentTenantSettings>(new AgentTenantSettings(), 0));
        }
    }

    /// <inheritdoc />
    public ValueTask<Versioned<AgentTenantSettings>> UpdateTenantSettingsAsync(Principal by, AgentTenantSettings settings, int expectedVersion, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Enter(by, "settings.write");
        lock (Gate)
        {
            var current = _tenants.GetValueOrDefault(by.Workspace)?.Version ?? 0;
            if (current != expectedVersion)
            {
                throw Conflict(Component);
            }

            var written = new Versioned<AgentTenantSettings>(settings, current + 1);
            _tenants[by.Workspace] = written;
            return ValueTask.FromResult(written);
        }
    }

    /// <inheritdoc />
    public ValueTask UpdateApprovalPolicyAsync(Principal by, AgentApprovalPolicy policy, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(policy);
        Enter(by, "policy.write");
        lock (Gate)
        {
            var current = _tenants.GetValueOrDefault(by.Workspace) ?? new Versioned<AgentTenantSettings>(new AgentTenantSettings(), 0);
            _tenants[by.Workspace] = new Versioned<AgentTenantSettings>(current.Value with { Approvals = policy }, current.Version + 1);
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<AgentRunStarted> StartRunAsync(Principal by, AgentRunStart start, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(start);
        Enter(by, "runs.start");
        lock (Gate)
        {
            if (_runs.TryGetValue((by.Workspace, start.Run), out var existing))
            {
                return ValueTask.FromResult(new AgentRunStarted(start.Run, existing.Session));
            }

            if (!_agents.TryGetValue((start.Agent, start.Version), out var agent))
            {
                throw Refusal("agent.unknown", $"There is no agent '{start.Agent}' version '{start.Version}'.", ErrorKind.NotFound);
            }

            var run = new FakeRun(agent, start.Session ?? ("ses_" + Guid.CreateVersion7(_time.GetUtcNow()).ToString("N"))) { Start = start };
            _runs[(by.Workspace, start.Run)] = run;
            Emit(start.Run, run, "run.started", new { agent = agent.Name, agentVersion = agent.Version, session = run.Session });
            if (agent.Question is { } question)
            {
                Wait(start.Run, run, PendingKind.Question, "WaitingForInput", "input.requested", new { question }, []);
            }
            else if (agent.ApprovalAssignees is { } assignees)
            {
                Wait(start.Run, run, PendingKind.ToolApproval, "WaitingForApproval", "approval.requested", new { tool = "tool", callId = "call-1" }, assignees);
            }
            else
            {
                Complete(start.Run, run);
            }

            return ValueTask.FromResult(new AgentRunStarted(start.Run, run.Session));
        }
    }

    private void Wait(RunId id, FakeRun run, PendingKind kind, string status, string type, object request, IReadOnlyList<string> assignees)
    {
        var item = new PendingItem($"{id.Value}/0/call-1", kind, id, Component)
        {
            Request = Json(request),
            Assignees = assignees,
            RaisedAt = _time.GetUtcNow(),
        };
        run.Pending.Add(item);
        // The payloads are Prism-Agents' own: the question at the top level, and a tool approval with its call, tool and approvers.
        Emit(id, run, type, kind == PendingKind.Question
            ? new { requestId = item.Id, question = item.Request.GetProperty("question").GetString() }
            : new { requestId = item.Id, callId = item.Request.GetProperty("callId").GetString(), tool = item.Request.GetProperty("tool").GetString(), approvers = assignees });
        Status(run, status);
    }

    private void Complete(RunId id, FakeRun run)
    {
        foreach (var delta in run.Agent.Deltas)
        {
            run.Events.Add(new ComponentEvent(null, "content.delta", _time.GetUtcNow(), Json(new { text = delta })) { Run = id });
        }

        if (run.Agent.InputTokens > 0 || run.Agent.OutputTokens > 0)
        {
            Emit(id, run, "run.completed", new { status = "completed", output = run.Agent.Output, usage = new { inputTokens = run.Agent.InputTokens, outputTokens = run.Agent.OutputTokens } });
        }
        else
        {
            Emit(id, run, "run.completed", new { status = "completed", output = run.Agent.Output });
        }

        Status(run, "Completed");
    }

    private void Status(FakeRun run, string status)
    {
        run.Status = status;
        run.StatusAt = _time.GetUtcNow();
    }

    private void Emit(RunId id, FakeRun run, string type, object payload) =>
        run.Events.Add(new ComponentEvent(run.Events.Count(e => e.Sequence is not null) + 1, type, _time.GetUtcNow(), Json(payload)) { Run = id });

    private FakeRun Require(Principal by, RunId run) => _runs.GetValueOrDefault((by.Workspace, run)) ?? throw NotFound("run");

    /// <inheritdoc />
    public ValueTask<AgentRunInfo?> GetRunAsync(Principal by, RunId run, CancellationToken ct)
    {
        Enter(by, "runs.read");
        lock (Gate)
        {
            return ValueTask.FromResult(_runs.TryGetValue((by.Workspace, run), out var found)
                ? new AgentRunInfo(run, found.Status, found.StatusAt, found.Events.Count(e => e.Sequence is not null))
                {
                    Pending = [.. found.Pending],
                    Output = found.Status == "Completed" ? found.Agent.Output : null,
                }
                : null);
        }
    }

    /// <summary>Seeds a run as Prism-Agents recorded it (T11.1): its record and its events in order, so that a test reads back a run it did not
    /// start here, a child run of a team or a flow's agent node among them.</summary>
    public FakeAgentPlane Recorded(WorkspaceId workspace, AgentRunRecord record, IEnumerable<ComponentEvent> events)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(events);
        lock (Gate)
        {
            var agent = new FakeAgent(record.Agent, record.AgentVersion ?? "1");
            var run = new FakeRun(agent, "ses_recorded") { Start = new AgentRunStart(agent.Name, agent.Version, record.Run) { DryRun = record.DryRun } };
            run.Events.AddRange(events.Select(e => e with { Run = e.Run ?? record.Run }));
            Status(run, record.Status);
            _runs[(workspace, record.Run)] = run;
            _records[(workspace, record.Run)] = record;
        }

        return this;
    }

    /// <inheritdoc />
    public ValueTask<AgentRunRecord?> GetRunRecordAsync(Principal by, RunId run, CancellationToken ct)
    {
        Enter(by, "runs.read");
        lock (Gate)
        {
            if (_records.TryGetValue((by.Workspace, run), out var record))
            {
                return ValueTask.FromResult<AgentRunRecord?>(record with { Status = _runs[(by.Workspace, run)].Status });
            }

            return ValueTask.FromResult(_runs.TryGetValue((by.Workspace, run), out var found)
                ? new AgentRunRecord(run, found.Agent.Name, found.Status) { AgentVersion = found.Agent.Version, DryRun = found.Start.DryRun }
                : null);
        }
    }

    /// <inheritdoc />
    public async IAsyncEnumerable<ComponentEvent> ReadEventsAsync(Principal by, RunId run, long afterSequence, bool follow, bool includeTree,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        Enter(by, "runs.read");
        List<ComponentEvent> events;
        lock (Gate)
        {
            // A transient delta is read with the events after the last sequenced one before it, as the component gives it once.
            var all = Require(by, run).Events;
            events = [.. all.Where((e, i) => e.Sequence > afterSequence || (e.Sequence is null && (all.Take(i).LastOrDefault(p => p.Sequence is not null)?.Sequence ?? 0) >= afterSequence))];
        }

        foreach (var item in events)
        {
            await Task.Yield();
            yield return item;
        }
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PendingItem>> GetPendingAsync(Principal by, RunId run, CancellationToken ct)
    {
        Enter(by, "runs.read");
        lock (Gate)
        {
            return ValueTask.FromResult<IReadOnlyList<PendingItem>>([.. Require(by, run).Pending]);
        }
    }

    /// <inheritdoc />
    public ValueTask AnswerAsync(Principal by, RunId run, string requestId, JsonElement answer, CancellationToken ct)
    {
        Enter(by, "runs.answer");
        lock (Gate)
        {
            var found = Require(by, run);
            var item = Take(found, requestId, PendingKind.Question);
            Emit(run, found, "input.received", new { requestId = item.Id, answer, answeredBy = by.Subject });
            Complete(run, found);
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask DecideAsync(Principal by, RunId run, string requestId, ApprovalDecision decision, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(decision);
        Enter(by, "approvals.decide");
        lock (Gate)
        {
            var found = Require(by, run);
            var item = found.Pending.FirstOrDefault(p => p.Id == requestId && p.Kind == PendingKind.ToolApproval)
                       ?? throw (found.Events.Any(e => e.Type == "approval.decided")
                           ? Refusal("run.already_answered", $"The request '{requestId}' was decided.", ErrorKind.Conflict)
                           : NotFound("request"));

            if (item.Assignees.Count > 0 && !item.Assignees.Any(a => a == by.Subject || (a.StartsWith("group:", StringComparison.Ordinal) && by.Groups.Contains(a[6..]))))
            {
                throw Refusal("approval.decision_refused", $"'{by.Subject}' is not one of the approvers of this request.", ErrorKind.Forbidden);
            }

            if (decision.Verdict == ApprovalVerdict.ApproveWithModification && decision.Modified is null)
            {
                throw Refusal("studio.plane.invalid_request", "An approval with modification carries the modified arguments.", ErrorKind.Validation);
            }

            found.Pending.Remove(item);
            Emit(run, found, "approval.decided", new { requestId, decision = decision.Verdict.ToString(), decidedBy = by.Subject, reason = decision.Reason });
            Complete(run, found);
        }

        return ValueTask.CompletedTask;
    }

    private static PendingItem Take(FakeRun run, string requestId, PendingKind kind)
    {
        var item = run.Pending.FirstOrDefault(p => p.Id == requestId && p.Kind == kind) ?? throw NotFound("request");
        run.Pending.Remove(item);
        return item;
    }

    /// <inheritdoc />
    public ValueTask CancelAsync(Principal by, RunId run, string? reason, CancellationToken ct) => Control(by, run, "runs.cancel", "Cancelled", "run.cancelled", reason, terminal: true);

    /// <inheritdoc />
    public ValueTask SuspendAsync(Principal by, RunId run, string? reason, CancellationToken ct) => Control(by, run, "runs.suspend", "Suspended", "run.suspended", reason, terminal: false);

    /// <inheritdoc />
    public ValueTask ResumeAsync(Principal by, RunId run, string? reason, CancellationToken ct) => Control(by, run, "runs.suspend", "Running", "run.resumed", reason, terminal: false);

    private ValueTask Control(Principal by, RunId run, string permission, string status, string type, string? reason, bool terminal)
    {
        Enter(by, permission);
        lock (Gate)
        {
            var found = Require(by, run);
            if (found.Status is "Completed" or "Failed" or "Cancelled")
            {
                throw Refusal("run.terminal", $"The run is {found.Status.ToLowerInvariant()}.", ErrorKind.Conflict);
            }

            if (terminal)
            {
                found.Pending.Clear();
            }

            Emit(run, found, type, new { reason });
            Status(found, status);
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<IReadOnlyList<PendingItem>> ListApprovalsAsync(Principal by, ApprovalQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        Enter(by, "runs.read");
        lock (Gate)
        {
            return ValueTask.FromResult<IReadOnlyList<PendingItem>>([.. _runs
                .Where(r => r.Key.Workspace == by.Workspace && (query.Run is null || r.Key.Run == query.Run))
                .SelectMany(r => r.Value.Pending)
                .Where(p => query.Assignees is null || p.Assignees.Count == 0 || p.Assignees.Intersect(query.Assignees, StringComparer.Ordinal).Any())
                .OrderBy(p => p.RaisedAt)
                .Take(query.Limit)]);
        }
    }

    private static string Chain(WorkspaceId? workspace) => workspace?.Value ?? "$system";

    /// <inheritdoc />
    public ValueTask WriteAuditAsync(WorkspaceId? workspace, AuditEntry entry, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Enter();
        lock (Gate)
        {
            var chain = Chain(workspace);
            if (!_audit.TryGetValue(chain, out var records))
            {
                _audit[chain] = records = [];
            }

            var sequence = records.Count + 1;
            var previous = records.Count == 0 ? string.Empty : records[^1].Hash;
            records.Add(new AuditRecordView(entry, sequence, $"{chain}:{sequence}", Convert.ToHexStringLower(
                System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(previous + JsonSerializer.Serialize(entry, Plans.PlanJson.Options))))));
        }

        return ValueTask.CompletedTask;
    }

    private List<AuditRecordView> Range(Principal by, AuditRange range) =>
        [.. (_audit.GetValueOrDefault(range.System ? Chain(null) : Chain(by.Workspace)) ?? [])
            .Where(r => r.Sequence >= range.FromSequence && (range.ToSequence is null || r.Sequence <= range.ToSequence)
                        && (range.Action is null || r.Entry.Action == range.Action) && (range.Run is null || r.Entry.Run == range.Run))];

    /// <inheritdoc />
    public ValueTask<AuditPage> QueryAuditAsync(Principal by, AuditQuery query, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(query);
        Enter(by, "audit.read");
        lock (Gate)
        {
            var all = Range(by, query);
            var page = all.Take(query.Limit).ToList();
            return ValueTask.FromResult(new AuditPage(page, all.Count > page.Count ? all[page.Count].Sequence : null));
        }
    }

    /// <inheritdoc />
    public ValueTask<AuditVerification> VerifyAuditAsync(Principal by, AuditRange range, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(range);
        Enter(by, "audit.verify");
        lock (Gate)
        {
            return ValueTask.FromResult(new AuditVerification(Intact: true, Range(by, range).Count));
        }
    }

    /// <inheritdoc />
    public async ValueTask ExportAuditAsync(Principal by, AuditRange range, Stream destination, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(range);
        ArgumentNullException.ThrowIfNull(destination);
        Enter(by, "audit.export");
        List<AuditRecordView> records;
        lock (Gate)
        {
            records = Range(by, range);
        }

        await JsonSerializer.SerializeAsync(destination, records, Plans.PlanJson.Options, ct);
    }

    private ValueTask<OperationRef> Operation(Principal by, string permission, Action remove)
    {
        Enter(by, permission);
        lock (Gate)
        {
            remove();
            var operation = new OperationRef(Component, "op_" + Guid.CreateVersion7(_time.GetUtcNow()).ToString("N")) { State = "Completed" };
            _operations.Add(operation);
            return ValueTask.FromResult(operation);
        }
    }

    /// <inheritdoc />
    public ValueTask<OperationRef> DeleteSessionAsync(Principal by, string agentSession, CancellationToken ct) => Operation(by, "data.delete", () =>
    {
        foreach (var key in _runs.Where(r => r.Key.Workspace == by.Workspace && r.Value.Session == agentSession).Select(r => r.Key).ToList())
        {
            _runs.Remove(key);
        }
    });

    /// <inheritdoc />
    public ValueTask<OperationRef> DeleteUserDataAsync(Principal by, string subject, CancellationToken ct) => Operation(by, "data.delete", () =>
    {
        foreach (var key in _runs.Where(r => r.Key.Workspace == by.Workspace && r.Value.Start.User == subject).Select(r => r.Key).ToList())
        {
            _runs.Remove(key);
        }
    });

    /// <inheritdoc />
    public ValueTask<OperationRef> DeleteTenantAsync(Principal by, CancellationToken ct)
    {
        if (!DeletionsWait)
        {
            return Operation(by, "tenants.manage", () => RemoveTenant(by.Workspace));
        }

        Enter(by, "tenants.manage");
        lock (Gate)
        {
            _deleting.Add(by.Workspace);
            var operation = new OperationRef(Component, "op_" + Guid.CreateVersion7(_time.GetUtcNow()).ToString("N"));
            _operations.Add(operation);
            return ValueTask.FromResult(operation);
        }
    }

    private void RemoveTenant(WorkspaceId workspace)
    {
        _tenants.Remove(workspace);
        _suspended.Remove(workspace);
        _audit.Remove(Chain(workspace));
        foreach (var key in _runs.Keys.Where(k => k.Workspace == workspace).ToList())
        {
            _runs.Remove(key);
        }
    }

    /// <summary>Whether a deletion of a tenant stays <c>Pending</c>, as Prism-Agents' does through its grace period, until
    /// <see cref="CompleteOperations"/>.</summary>
    public bool DeletionsWait { get; set; }

    /// <summary>Whether the workspace has a tenant.</summary>
    public bool HasTenant(WorkspaceId workspace)
    {
        lock (Gate)
        {
            return _tenants.ContainsKey(workspace);
        }
    }

    /// <summary>Whether the workspace's tenant is suspended.</summary>
    public bool IsSuspended(WorkspaceId workspace)
    {
        lock (Gate)
        {
            return _suspended.Contains(workspace);
        }
    }

    /// <summary>Completes every operation that waits.</summary>
    public void CompleteOperations()
    {
        lock (Gate)
        {
            for (var i = 0; i < _operations.Count; i++)
            {
                _operations[i] = _operations[i] with { State = "Completed" };
            }

            foreach (var workspace in _deleting.ToList())
            {
                RemoveTenant(workspace);
            }

            _deleting.Clear();
        }
    }

    /// <inheritdoc />
    public ValueTask SuspendTenantAsync(Principal by, string reason, CancellationToken ct)
    {
        Enter(by, "tenants.manage");
        lock (Gate)
        {
            if (!_tenants.ContainsKey(by.Workspace))
            {
                throw NotFound("tenant");
            }

            if (!_suspended.Add(by.Workspace))
            {
                throw Refusal("tenant.suspended", "The tenant is suspended.", ErrorKind.Conflict);
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask ResumeTenantAsync(Principal by, CancellationToken ct)
    {
        Enter(by, "tenants.manage");
        lock (Gate)
        {
            if (!_suspended.Remove(by.Workspace))
            {
                throw Refusal("tenant.not_suspended", "The tenant is not suspended.", ErrorKind.Conflict);
            }
        }

        return ValueTask.CompletedTask;
    }

    /// <inheritdoc />
    public ValueTask<OperationRef?> GetOperationAsync(Principal by, string operation, CancellationToken ct)
    {
        Enter(by, "tenants.manage");
        lock (Gate)
        {
            return ValueTask.FromResult(_operations.FirstOrDefault(o => o.Id == operation));
        }
    }

    /// <inheritdoc />
    public ValueTask<SandboxProbeResult> ProbeSandboxAsync(Principal by, Plans.SandboxPlan sandbox, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(sandbox);
        Enter(by, null);
        var isolation = SandboxIsolation ?? throw Unsupported();
        var order = new[] { "None", "SharedKernel", "UserSpaceKernel", "VirtualMachine" };
        var healthy = Array.IndexOf(order, isolation) >= Array.IndexOf(order, sandbox.Isolation);
        return ValueTask.FromResult(new SandboxProbeResult(isolation, healthy) { Detail = healthy ? null : $"The provider gives {isolation}; the profile needs {sandbox.Isolation}." });
    }

    /// <inheritdoc />
    public ValueTask<SandboxRunResult> RunInSandboxAsync(Principal by, Plans.SandboxPlan sandbox, SandboxRunRequest request, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(request);
        Enter(by, null);
        _ = SandboxIsolation ?? throw Unsupported();
        return ValueTask.FromResult(new SandboxRunResult(0, request.Code, string.Empty));
    }

    /// <summary>The MCP double: the tools each server lists now, by its address. A server at an address not here does not answer.</summary>
    public ConcurrentDictionary<string, IReadOnlyList<McpToolInfo>> McpServers { get; } = new(StringComparer.Ordinal);

    /// <summary>The names of the servers whose lists were read, in order.</summary>
    public ConcurrentQueue<string> McpReads { get; } = new();

    /// <inheritdoc />
    public ValueTask<McpToolList> ListMcpToolsAsync(Principal by, AgentMcpServer server, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(server);
        Enter(by, null);
        McpReads.Enqueue(server.Name);
        if (!McpServers.TryGetValue(server.Url.AbsoluteUri, out var tools))
        {
            throw new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnavailable, $"The MCP server '{server.Name}' did not answer."));
        }

        var ordered = tools.OrderBy(t => t.Name, StringComparer.Ordinal).ToList();
        return ValueTask.FromResult(new McpToolList(McpHashOf(ordered), ordered));
    }

    /// <summary>The double's hash of a tool list: each tool's name, description, schema and risk, in the order of the names.</summary>
    public static string McpHashOf(IEnumerable<McpToolInfo> tools)
    {
        var text = new StringBuilder();
        foreach (var tool in tools.OrderBy(t => t.Name, StringComparer.Ordinal))
        {
            text.Append(tool.Name).Append('\u001f').Append(tool.Description).Append('\u001f')
                .Append(tool.InputSchema.ValueKind == JsonValueKind.Undefined ? "{}" : tool.InputSchema.GetRawText()).Append('\u001f').Append(tool.Risk).Append('\u001e');
        }

        return "sha256:" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())));
    }

    private static PlaneException Unsupported() => new(StudioErrors.Create(StudioErrors.PlaneUnsupported, "The fake agent plane has no sandbox."));
}
