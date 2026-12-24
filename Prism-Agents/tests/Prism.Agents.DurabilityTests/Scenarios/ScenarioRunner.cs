using System.Text.Json;
using Microsoft.Extensions.AI;
using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using ApprovalOutcome = Prism.Agents.Hosting.ApprovalOutcome;
using IAuditStore = Prism.Agents.Storage.IAuditStore;
using RunStatus = Prism.Agents.Runs.RunStatus;

namespace Prism.Agents.DurabilityTests.Scenarios;

/// <summary>Runs one reference scenario on two host processes over a backend, with the case's fault: the run is started on the first process;
/// a process the fault kills is torn down, and another is started when none is left alive; an approval or a question is answered through a
/// process that is alive, as an approver or the user would, again if the process that took the answer was killed before it was durable. The
/// outcome is read from the shared stores once the run has ended.</summary>
public static class ScenarioRunner
{
    public static readonly TimeSpan Patience = TimeSpan.FromSeconds(90);

    public static async Task<CaseOutcome> RunAsync(DurableBackend backend, string scenario, FaultPlan plan, CancellationToken ct, Action<DurableProcessOptions>? more = null)
    {
        var model = new ScenarioModel();
        var ledger = new SideEffectLedger();
        var gateways = new List<IAsyncDisposable>();
        await using var rig = new DurableRig(backend, plan);
        try
        {
            var scenarioProcess = await ReferenceScenarios.ProcessAsync(model, ledger, gateways);
            Action<DurableProcessOptions> compose = o =>
            {
                scenarioProcess(o);
                more?.Invoke(o);
            };
            var first = await rig.StartAsync("a", compose);
            await rig.StartAsync("b", compose);
            var started = Task.Run(async () => await first.Get<IAgentRunner>().StartAsync(new RunRequest
            {
                Agent = "support",
                Input = [new ChatMessage(ChatRole.User, scenario)],
                User = new RunPrincipal(new UserId(ReferenceScenarios.User)),
            }, ct), ct);

            using var patience = CancellationTokenSource.CreateLinkedTokenSource(ct);
            patience.CancelAfter(Patience);
            Task? answering = null;
            var spawned = 0;
            RunRecord? record = null;
            while (record is null)
            {
                patience.Token.ThrowIfCancellationRequested();
                if (plan.KilledOn is { } killed && rig.Processes.Single(p => p.Gate == killed) is { Stopped: false } victim)
                {
                    await victim.KillAsync();
                }

                if (rig.Live.Count == 0)
                {
                    await rig.StartAsync("c" + ++spawned, compose);
                }

                if (plan.Root is not { } run)
                {
                    await Task.Delay(10, patience.Token);
                    continue;
                }

                var live = rig.Live[0];
                try
                {
                    // Ended when both the record and the host say so: the instance's last checkpoints are written by then.
                    var stored = await live.Get<IRunStore>().GetAsync(ReferenceScenarios.Tenant, run, patience.Token);
                    var state = await live.Host.GetStateAsync(ReferenceScenarios.Tenant, run, patience.Token);
                    if (stored is { IsTerminal: true } && state is { Status: RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled })
                    {
                        record = stored;
                        break;
                    }

                    if (state is { Pending.Count: > 0 } && answering is null or { IsCompleted: true })
                    {
                        answering = AnswerAsync(live, run, state, patience.Token);
                    }
                }
                catch (Exception e) when (e is ProcessKilledException or ObjectDisposedException or AgentException)
                {
                }

                await Task.Delay(20, patience.Token);
            }

            if (answering is not null)
            {
                await answering;
            }

            if (started.IsFaulted)
            {
                // The start's call failed only where its process was killed while the run was being admitted: the run went on.
                _ = started.Exception;
            }

            return await OutcomeAsync(rig, plan, model, ledger, record, ct);
        }
        finally
        {
            foreach (var gateway in gateways)
            {
                await gateway.DisposeAsync();
            }
        }
    }

    // An approver approves each pending approval, and the user answers a question with "42". A decision that is refused because one was
    // already made, or that fails with its process, changes nothing; the loop asks again while the run waits.
    private static async Task AnswerAsync(DurableProcess process, RunId run, RunHostState state, CancellationToken ct)
    {
        var control = process.Get<IRunControl>();
        foreach (var request in state.Pending)
        {
            try
            {
                if (request.Kind == PendingRequestKind.Input)
                {
                    await control.AnswerAsync(Callers.Of(ReferenceScenarios.User, []), run, request.RequestId, JsonElement.Parse("\"42\""), ct);
                }
                else
                {
                    await control.DecideAsync(Callers.Of(ReferenceScenarios.Approver), run, request.RequestId, ApprovalOutcome.Approve(ReferenceScenarios.Approver), ct);
                }
            }
            catch (Exception e) when (e is AgentException or ProcessKilledException or ObjectDisposedException or InvalidOperationException)
            {
            }
        }

        await Task.Delay(200, ct);
    }

    private static async Task<CaseOutcome> OutcomeAsync(DurableRig rig, FaultPlan plan, ScenarioModel model, SideEffectLedger ledger, RunRecord root, CancellationToken ct)
    {
        var live = rig.Live[0];
        var tenant = ReferenceScenarios.Tenant;
        var tree = (await live.Get<IRunStore>().ListAsync(tenant, new RunQuery { RootRun = root.Id, Limit = 50 }, ct)).Items.OrderBy(r => r.Depth).ThenBy(r => r.CreatedAt).ToList();
        var audit = await live.Get<IAuditStore>().VerifyAsync(tenant, AuditRange.All, ct);
        var session = await live.Get<ISessionStore>().GetAsync(tenant, root.Session, ct);
        var approvals = new List<(ApprovalState State, int Decisions)>();
        using (TenantScope.Begin(tenant.Value))
        {
            if (await live.Get<IInstanceStore>().FindByIdempotencyKeyAsync(tenant.Value, root.Id.ToString(), ct) is { } instance)
            {
                var store = live.Get<IApprovalStore>();
                foreach (var approval in await store.ListForInstanceAsync(instance.InstanceId, ct))
                {
                    approvals.Add((approval.State, (await store.GetDecisionsAsync(approval.ApprovalId, ct)).Count));
                }
            }
        }

        return new CaseOutcome
        {
            Point = plan.At,
            Before = plan.Before,
            KilledOn = plan.KilledOn?.Process,
            Root = root,
            Child = tree.Count > 1 ? tree[1] : null,
            Runs = tree.Count,
            SessionAgent = session?.ActiveAgent,
            ModelCalls = model.Calls,
            Effects = ledger.Effects,
            Writes = plan.Writes,
            AuditIntact = audit.Intact,
            Approvals = approvals,
        };
    }
}

/// <summary>What a case of a scenario came to, and what must hold of it against the run without a fault.</summary>
public sealed class CaseOutcome
{
    public string? Point { get; init; }

    public bool Before { get; init; }

    public string? KilledOn { get; init; }

    public required RunRecord Root { get; init; }

    public RunRecord? Child { get; init; }

    public int Runs { get; init; }

    public string? SessionAgent { get; init; }

    public int ModelCalls { get; init; }

    public required IReadOnlyList<SideEffect> Effects { get; init; }

    public required IReadOnlyList<WriteRecord> Writes { get; init; }

    public bool AuditIntact { get; init; }

    public required IReadOnlyList<(ApprovalState State, int Decisions)> Approvals { get; init; }

    /// <summary>The enumerated writes, in order.</summary>
    public IReadOnlyList<string> Points => [.. Writes.Where(w => !w.Point.StartsWith('~')).Select(w => w.Point)];

    public string Name => Point is null ? "no fault" : $"{(Before ? "before" : "after")} '{Point}'";

    /// <summary>What does not hold, against the clean run (design 13, section 10; plan 05, WP-4.13, <c>CrashAtEveryWriteTests</c>).</summary>
    public IEnumerable<string> Check(CaseOutcome clean)
    {
        if (Point is not null && KilledOn is null)
        {
            yield return $"{Name}: no process was killed";
        }

        if (Root.Status != clean.Root.Status || Root.Output != clean.Root.Output || Root.EndReason != clean.Root.EndReason)
        {
            yield return $"{Name}: the run ended {Root.Status} ({Root.EndReason}, {Root.Error?.Code}: {Root.Error?.Message}) with '{Root.Output}', not as the clean run did";
        }

        if (Runs != clean.Runs || Root.StepCount != clean.Root.StepCount || Root.ActiveAgent != clean.Root.ActiveAgent || SessionAgent != clean.SessionAgent)
        {
            yield return $"{Name}: {Runs} runs, the root at {Root.StepCount} steps under '{Root.ActiveAgent}', the session with '{SessionAgent}'";
        }

        if (Child is not null && (Child.Status != clean.Child!.Status || Child.Output != clean.Child.Output || Child.StepCount != clean.Child.StepCount))
        {
            yield return $"{Name}: the child ended {Child.Status} with '{Child.Output}' after {Child.StepCount} steps";
        }

        // The model is asked again only for a response that was lost before it was journalled (T1).
        var lostResponse = Before && Point?.StartsWith("T1 ", StringComparison.Ordinal) == true;
        if (ModelCalls != clean.ModelCalls + (lostResponse ? 1 : 0))
        {
            yield return $"{Name}: the model was called {ModelCalls} times, against {clean.ModelCalls} in the clean run";
        }

        // A tool whose result was recorded is called once; one that was running when its process was killed is called again, with the same
        // call id, by another process (design 13, section 10).
        foreach (var call in Effects.GroupBy(e => (e.Run, e.CallId)))
        {
            var effects = call.ToList();
            var recordedByVictim = Writes.Any(w => w.Process == KilledOn && w.Point.StartsWith("T4 ", StringComparison.Ordinal) && w.Point.EndsWith(" " + call.Key.CallId, StringComparison.Ordinal));
            var ranInVictim = effects.Any(e => e.Process == KilledOn);
            var allowed = ranInVictim && !recordedByVictim ? 2 : 1;
            if (effects.Count > allowed || (effects.Count == 2 && effects[0].Process == effects[1].Process))
            {
                yield return $"{Name}: {effects[0].Tool} ran {effects.Count} times for the call {call.Key.CallId} ({string.Join(", ", effects.Select(e => e.Process))})";
            }
        }

        var calls = Effects.Select(e => e.CallId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        var cleanCalls = clean.Effects.Select(e => e.CallId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal);
        if (!calls.SequenceEqual(cleanCalls, StringComparer.Ordinal))
        {
            yield return $"{Name}: the tools ran for the calls {string.Join(", ", calls)}, not {string.Join(", ", cleanCalls)}";
        }

        // The journal has no duplicate step: a response, a result, a commit and a child are each written once.
        foreach (var repeated in Points.Where(p => p.StartsWith("T1 ", StringComparison.Ordinal) || p.StartsWith("T4 ", StringComparison.Ordinal)
                || p.StartsWith("T5 ", StringComparison.Ordinal) || p.StartsWith("create ", StringComparison.Ordinal))
            .GroupBy(p => p, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            yield return $"{Name}: '{repeated.Key}' was written {repeated.Count()} times";
        }

        if (!AuditIntact)
        {
            yield return $"{Name}: the audit chain does not verify";
        }

        // No approval is lost or applied twice.
        if (Approvals.Count != clean.Approvals.Count || Approvals.Any(a => a.State != ApprovalState.Approved || a.Decisions != 1))
        {
            yield return $"{Name}: the approvals are {string.Join(", ", Approvals.Select(a => $"{a.State} with {a.Decisions} decisions"))}";
        }
    }
}
