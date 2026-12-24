using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Prism.Agents.Audit;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using CheckpointInfo = Microsoft.Agents.AI.Workflows.CheckpointInfo;

namespace Prism.Agents.DurabilityTests.Rig;

/// <summary>What a <see cref="FaultPlan"/> does at its write.</summary>
public enum FaultKind
{
    /// <summary>The process that makes the write dies there, before the write or just after it is durable.</summary>
    Kill,

    /// <summary>The write fails with an exception, every time, and the process lives on.</summary>
    Fail,

    /// <summary>The write waits for <see cref="FaultPlan.Delay"/> first.</summary>
    Delay,
}

/// <summary>One write of a run, as the writes of a reference scenario are enumerated: its point and the process that made it.</summary>
public sealed record WriteRecord(string Point, string Process);

/// <summary>The fault of one test case, and the record of every write made in it, across every process of the rig. A write is named by its point,
/// which does not depend on identifiers made at run time: <c>T1 root step 0</c>, <c>T3 child1 step 0 r1</c>, <c>create child1</c>,
/// <c>checkpoint 3</c>. Writes that are not enumerated (the admission of the root, the host's reference, the projection) are recorded under
/// names that start with <c>~</c>, and never fault.</summary>
public sealed class FaultPlan
{
    private readonly ConcurrentDictionary<RunId, string> _roles = new();
    private readonly ConcurrentDictionary<string, int> _checkpoints = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<WriteRecord> _writes = new();
    private int _children;
    private int _fired;

    /// <summary>The write to fault at; none when null.</summary>
    public string? At { get; init; }

    /// <summary>Whether a kill comes before the write, rather than just after it is durable.</summary>
    public bool Before { get; init; }

    public FaultKind Kind { get; init; } = FaultKind.Kill;

    public TimeSpan Delay { get; init; } = TimeSpan.FromSeconds(1);

    /// <summary>The root run of the case: the first run created.</summary>
    public RunId? Root { get; private set; }

    /// <summary>The process that the kill fell on, once it has.</summary>
    public ProcessGate? KilledOn { get; private set; }

    /// <summary>Every write made, in order, by every process.</summary>
    public IReadOnlyList<WriteRecord> Writes => [.. _writes];

    /// <summary>The enumerated writes, in order.</summary>
    public IReadOnlyList<string> Points => [.. _writes.Where(w => !w.Point.StartsWith('~')).Select(w => w.Point)];

    /// <summary>The point of a write of the step journal.</summary>
    public string Journal(string kind, RunId run, int step, string? callId = null) =>
        callId is null ? $"{kind} {RoleOf(run)} step {step}" : $"{kind} {RoleOf(run)} step {step} {callId}";

    /// <summary>The point of a run's creation: the first run created is the root, whose admission is not enumerated.</summary>
    public string Create(RunId run)
    {
        if (_roles.IsEmpty && _roles.TryAdd(run, "root"))
        {
            Root = run;
        }

        if (_roles.TryGetValue(run, out var known) && known == "root")
        {
            return "~create root";
        }

        return "create " + RoleOf(run);
    }

    /// <summary>The point of the next checkpoint of an instance.</summary>
    public string Checkpoint(string session) => $"checkpoint {_checkpoints.AddOrUpdate(session, 1, (_, n) => n + 1)}";

    /// <summary>Makes a write through the plan, for the process behind <paramref name="gate"/>.</summary>
    public async ValueTask<T> WriteAsync<T>(ProcessGate gate, string point, Func<ValueTask<T>> write)
    {
        gate.ThrowIfDead();
        var faulted = At is not null && string.Equals(point, At, StringComparison.Ordinal) && !point.StartsWith('~');
        switch (Kind)
        {
            case FaultKind.Fail when faulted:
                throw new InvalidOperationException($"The store failed the write {point} (fault injection).");
            case FaultKind.Delay when faulted:
                await Task.Delay(Delay);
                break;
            case FaultKind.Kill when faulted && Before && Interlocked.Exchange(ref _fired, 1) == 0:
                KilledOn = gate;
                gate.Die();
                await gate.FreezeAsync();
                break;
        }

        var result = await write();
        _writes.Enqueue(new WriteRecord(point, gate.Process));
        if (Kind == FaultKind.Kill && faulted && !Before && Interlocked.Exchange(ref _fired, 1) == 0)
        {
            KilledOn = gate;
            gate.Die();
            await gate.FreezeAsync();
        }

        return result;
    }

    public ValueTask WriteAsync(ProcessGate gate, string point, Func<ValueTask> write) => new(WriteAsync<bool>(gate, point, async () =>
    {
        await write();
        return true;
    }).AsTask());

    private string RoleOf(RunId run) => _roles.GetOrAdd(run, _ => "child" + Interlocked.Increment(ref _children));
}

/// <summary>The step journal of one process, its writes through the case's <see cref="FaultPlan"/> (T1 to T5 of design 04, section 5.4).</summary>
internal sealed class FaultInjectingJournal(IStepJournal inner, FaultPlan plan, ProcessGate gate) : IStepJournal
{
    public StoreDescriptor Descriptor => inner.Descriptor;

    public ValueTask<StepJournalView> ReadAsync(TenantId tenant, RunId run, int stepIndex, CancellationToken ct)
    {
        gate.ThrowIfDead();
        return inner.ReadAsync(tenant, run, stepIndex, ct);
    }

    public ValueTask RecordResponseAsync(TenantId tenant, RunId run, int stepIndex, ModelResponseRecord response, IReadOnlyList<ToolCallRecord> calls, CancellationToken ct) =>
        plan.WriteAsync(gate, plan.Journal("T1", run, stepIndex), () => inner.RecordResponseAsync(tenant, run, stepIndex, response, calls, ct));

    public ValueTask RecordDecisionsAsync(TenantId tenant, RunId run, int stepIndex, IReadOnlyList<ToolCallDecision> decisions, CancellationToken ct) =>
        plan.WriteAsync(gate, plan.Journal("T2", run, stepIndex), () => inner.RecordDecisionsAsync(tenant, run, stepIndex, decisions, ct));

    public ValueTask<int> MarkCallStartedAsync(TenantId tenant, RunId run, int stepIndex, string callId, DateTimeOffset startedAt, CancellationToken ct) =>
        plan.WriteAsync(gate, plan.Journal("T3", run, stepIndex, callId), () => inner.MarkCallStartedAsync(tenant, run, stepIndex, callId, startedAt, ct));

    public ValueTask RecordResultAsync(TenantId tenant, RunId run, int stepIndex, string callId, ToolResultRecord result, AuditRecordDraft audit, CancellationToken ct) =>
        plan.WriteAsync(gate, plan.Journal("T4", run, stepIndex, callId), () => inner.RecordResultAsync(tenant, run, stepIndex, callId, result, audit, ct));

    public ValueTask<StepCommitResult> CommitStepAsync(TenantId tenant, RunId run, int stepIndex, StepCommit commit, CancellationToken ct) =>
        plan.WriteAsync(gate, plan.Journal("T5", run, stepIndex), () => inner.CommitStepAsync(tenant, run, stepIndex, commit, ct));

    public ValueTask<bool> RecordProposedArgumentsAsync(TenantId tenant, RunId run, int stepIndex, string callId, JsonElement arguments, string sha256, CancellationToken ct) =>
        plan.WriteAsync(gate, "~proposal", () => inner.RecordProposedArgumentsAsync(tenant, run, stepIndex, callId, arguments, sha256, ct));
}

/// <summary>The run store of one process, its writes through the case's <see cref="FaultPlan"/>: the creation of a child run is enumerated; the
/// root's admission, the host's reference and the projection are not.</summary>
internal sealed class FaultInjectingRunStore(IRunStore inner, FaultPlan plan, ProcessGate gate) : IRunStore
{
    public StoreDescriptor Descriptor => inner.Descriptor;

    public ValueTask<RunAdmission> CreateAsync(TenantId tenant, NewRun run, CancellationToken ct) =>
        plan.WriteAsync(gate, plan.Create(run.Id), () => inner.CreateAsync(tenant, run, ct));

    public ValueTask<RunRecord?> GetAsync(TenantId tenant, RunId run, CancellationToken ct)
    {
        gate.ThrowIfDead();
        return inner.GetAsync(tenant, run, ct);
    }

    public ValueTask<RunRecord?> FindByIdempotencyKeyAsync(TenantId tenant, string idempotencyKey, CancellationToken ct)
    {
        gate.ThrowIfDead();
        return inner.FindByIdempotencyKeyAsync(tenant, idempotencyKey, ct);
    }

    public ValueTask<Page<RunRecord>> ListAsync(TenantId tenant, RunQuery query, CancellationToken ct)
    {
        gate.ThrowIfDead();
        return inner.ListAsync(tenant, query, ct);
    }

    public ValueTask SetHostReferenceAsync(TenantId tenant, RunId run, string hostReference, CancellationToken ct) =>
        plan.WriteAsync(gate, "~host", () => inner.SetHostReferenceAsync(tenant, run, hostReference, ct));

    public ValueTask<bool> ProjectAsync(TenantId tenant, RunId run, RunProjection projection, CancellationToken ct) =>
        plan.WriteAsync(gate, "~project", () => inner.ProjectAsync(tenant, run, projection, ct));

    public ValueTask DeleteAsync(TenantId tenant, RunId run, CancellationToken ct) =>
        plan.WriteAsync(gate, "~delete", () => inner.DeleteAsync(tenant, run, ct));
}

/// <summary>Prism AI Workflow's checkpoint store of one process, under the host's own decorator: each checkpoint of an instance is a write
/// (design 13, section 10: "and at the checkpoint").</summary>
internal sealed class FaultInjectingCheckpointStore(ICheckpointStore<JsonElement> inner, FaultPlan plan, ProcessGate gate) : ICheckpointStore<JsonElement>
{
    public ValueTask<CheckpointInfo> CreateCheckpointAsync(string sessionId, JsonElement value, CheckpointInfo? parent = null) =>
        plan.WriteAsync(gate, plan.Checkpoint(sessionId), () => inner.CreateCheckpointAsync(sessionId, value, parent));

    public ValueTask<IEnumerable<CheckpointInfo>> RetrieveIndexAsync(string sessionId, CheckpointInfo? withParent = null)
    {
        gate.ThrowIfDead();
        return inner.RetrieveIndexAsync(sessionId, withParent);
    }

    public ValueTask<JsonElement> RetrieveCheckpointAsync(string sessionId, CheckpointInfo key)
    {
        gate.ThrowIfDead();
        return inner.RetrieveCheckpointAsync(sessionId, key);
    }
}
