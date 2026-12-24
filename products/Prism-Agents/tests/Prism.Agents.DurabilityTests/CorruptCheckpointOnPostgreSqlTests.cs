using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.DurabilityTests.Scenarios;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using ApprovalOutcome = Prism.Agents.Hosting.ApprovalOutcome;
using CheckpointInfo = Microsoft.Agents.AI.Workflows.CheckpointInfo;
using RunStatus = Prism.Agents.Runs.RunStatus;

namespace Prism.Agents.DurabilityTests;

/// <summary>WP-4.2's <c>CorruptCheckpointTests</c> in the integration tier (design 13, section 10, "Bad checkpoint"; STA-9): on PostgreSQL, a
/// checkpoint the parked run resumes from that is truncated, of the wrong type, or fails its integrity check is reported, and the run resumes
/// from the previous one, the journal replaying the step committed since: the approved refund runs once and the model is asked nothing again.
/// When the previous one is damaged too, the run ends as <c>HostFailed</c> with <c>checkpoint.corrupt</c>, at once. None loops. The component
/// cases on the in-memory stores are in <c>Prism.Agents.PrismWorkflow.Tests</c>.</summary>
[Trait("Category", "Integration")]
[Collection(PostgresCollection.Name)]
public sealed class CorruptCheckpointOnPostgreSqlTests(PostgresServer server)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TheoryData<CheckpointDamage> Damages => [CheckpointDamage.Truncated, CheckpointDamage.WrongType, CheckpointDamage.FailsIntegrity];

    [Theory]
    [MemberData(nameof(Damages))]
    public async Task A_damaged_checkpoint_falls_back_to_the_previous_one_and_the_journal_replays_nothing(CheckpointDamage damage)
    {
        await using var run = await ParkedRunAsync();
        run.Damaging.Damage(run.Latest, damage);

        await run.DecideAsync();

        var record = await run.EndedAsync();
        (record.Status, record.Output).Should().Be((RunStatus.Completed, "Order 42 is refunded."));
        run.Ledger.Effects.Select(e => e.Tool).Should().Equal(["find_order", "refund_order"], "the step committed since the previous checkpoint is replayed from the journal");
        run.Model.Calls.Should().Be(3, "no response is asked for again");
        run.Damaging.Reads(run.Latest).Should().Be(1, "none loops");
    }

    [Theory]
    [MemberData(nameof(Damages))]
    public async Task When_the_previous_checkpoint_is_damaged_too_the_run_ends_with_checkpoint_corrupt_at_once(CheckpointDamage damage)
    {
        await using var run = await ParkedRunAsync();
        run.Damaging.Damage(run.Latest, damage);
        run.Damaging.Damage(run.Previous, CheckpointDamage.FailsIntegrity);

        await run.DecideAsync();

        var record = await run.EndedAsync();
        (record.Status, record.EndReason, record.Error!.Code).Should().Be((RunStatus.Failed, RunEndReason.HostFailed, AgentErrorCodes.CheckpointCorrupt));
        record.Error.Message.Should().Contain(run.Latest).And.Contain(run.Previous);
        run.Ledger.Effects.Select(e => e.Tool).Should().Equal(["find_order"], "the refund never runs");
        run.Damaging.Reads(run.Latest).Should().Be(1, "none loops");
    }

    // The run of LookUpThenRefund, parked on the approval of its second step, and the checkpoint it resumes from and the one before.
    private async Task<ParkedRun> ParkedRunAsync()
    {
        var model = new ScenarioModel();
        var ledger = new SideEffectLedger();
        var damaging = new DamagingCheckpointStore();
        var gateways = new List<IAsyncDisposable>();
        var compose = await ReferenceScenarios.ProcessAsync(model, ledger, gateways);
        var rig = new DurableRig(await server.NewBackendAsync());
        var process = await rig.StartAsync("a", o =>
        {
            compose(o);
            o.Workflow = host => host.ConfigureServices(s =>
            {
                var inner = s.Last(d => d.ServiceType == typeof(ICheckpointStore<JsonElement>));
                s.AddSingleton(sp => damaging.Over((ICheckpointStore<JsonElement>)inner.ImplementationFactory!(sp)));
            });
        });
        var handle = await process.Get<IAgentRunner>().StartAsync(new RunRequest
        {
            Agent = "support",
            Input = [new ChatMessage(ChatRole.User, ReferenceScenarios.LookUpThenRefund)],
            User = new RunPrincipal(new UserId(ReferenceScenarios.User)),
        }, Ct);
        var parked = await ScriptedHostStates.UntilAsync(() => process.Host.GetStateAsync(ReferenceScenarios.Tenant, handle.Id, Ct).AsTask(),
            s => s is { Status: RunStatus.WaitingForApproval, Pending.Count: > 0 });
        string latest, previous;
        using (TenantScope.Begin(ReferenceScenarios.Tenant.Value))
        {
            var instance = (await process.Get<IInstanceStore>().FindByIdempotencyKeyAsync(ReferenceScenarios.Tenant.Value, handle.Id.ToString(), Ct))!;
            var ids = (await process.Get<ICheckpointStore<JsonElement>>().RetrieveIndexAsync(instance.InstanceId)).Select(c => c.CheckpointId).ToList();
            var at = ids.IndexOf(instance.LatestCheckpointId!);
            at.Should().BeGreaterThan(0, "the run parks at its second step, after a checkpoint of its first");
            (latest, previous) = (ids[at], ids[at - 1]);
        }

        return new ParkedRun(rig, gateways, process, handle.Id, parked!.Pending.Single().RequestId, model, ledger, damaging, latest, previous);
    }

    private sealed record ParkedRun(DurableRig Rig, List<IAsyncDisposable> Gateways, DurableProcess Process, RunId Run, string Request, ScenarioModel Model,
        SideEffectLedger Ledger, DamagingCheckpointStore Damaging, string Latest, string Previous) : IAsyncDisposable
    {
        public async Task DecideAsync() => await Process.Get<IRunControl>().DecideAsync(Callers.Of(ReferenceScenarios.Approver), Run, Request,
            ApprovalOutcome.Approve(ReferenceScenarios.Approver), Ct);

        public async Task<RunRecord> EndedAsync()
        {
            await ScriptedHostStates.UntilAsync(() => Process.Host.GetStateAsync(ReferenceScenarios.Tenant, Run, Ct).AsTask(),
                s => s is { Status: RunStatus.Completed or RunStatus.Failed or RunStatus.Cancelled });
            return (await ScriptedHostStates.UntilAsync(() => Process.Get<IRunStore>().GetAsync(ReferenceScenarios.Tenant, Run, Ct).AsTask(), r => r is { IsTerminal: true }))!;
        }

        public async ValueTask DisposeAsync()
        {
            await Rig.DisposeAsync();
            foreach (var gateway in Gateways)
            {
                await gateway.DisposeAsync();
            }
        }
    }
}

/// <summary>Waiting on a condition with a deadline.</summary>
internal static class ScriptedHostStates
{
    public static async Task<T> UntilAsync<T>(Func<Task<T>> read, Func<T, bool> until)
    {
        using var patience = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        patience.CancelAfter(TimeSpan.FromSeconds(60));
        while (true)
        {
            var value = await read();
            if (until(value))
            {
                return value;
            }

            await Task.Delay(20, patience.Token);
        }
    }
}

/// <summary>How a checkpoint is damaged in its store.</summary>
public enum CheckpointDamage
{
    /// <summary>Its bytes are cut short: the store cannot decode them.</summary>
    Truncated,

    /// <summary>It is a JSON value that is not a checkpoint.</summary>
    WrongType,

    /// <summary>Its payload was changed after it was written.</summary>
    FailsIntegrity,
}

/// <summary>A checkpoint store, under the host's decorator, that damages the checkpoints it is told to as they are read, and counts the reads of
/// each.</summary>
public sealed class DamagingCheckpointStore
{
    private readonly ConcurrentDictionary<string, CheckpointDamage> _damaged = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, int> _reads = new(StringComparer.Ordinal);

    public void Damage(string checkpointId, CheckpointDamage damage) => _damaged[checkpointId] = damage;

    public int Reads(string checkpointId) => _reads.GetValueOrDefault(checkpointId);

    public ICheckpointStore<JsonElement> Over(ICheckpointStore<JsonElement> inner) => new Store(this, inner);

    private JsonElement Read(CheckpointInfo key, JsonElement stored)
    {
        _reads.AddOrUpdate(key.CheckpointId, 1, (_, n) => n + 1);
        if (!_damaged.TryGetValue(key.CheckpointId, out var damage))
        {
            return stored;
        }

        switch (damage)
        {
            case CheckpointDamage.Truncated:
                var bytes = Encoding.UTF8.GetBytes(stored.GetRawText());
                return JsonSerializer.Deserialize<JsonElement>(bytes.AsSpan(0, bytes.Length / 2));
            case CheckpointDamage.WrongType:
                return JsonElement.Parse("""["not", "a", "checkpoint"]""");
            default:
                var node = System.Text.Json.Nodes.JsonNode.Parse(stored.GetRawText())!;
                node["payload"]!["tampered"] = true;
                return JsonElement.Parse(node.ToJsonString());
        }
    }

    private sealed class Store(DamagingCheckpointStore owner, ICheckpointStore<JsonElement> inner) : ICheckpointStore<JsonElement>
    {
        public ValueTask<CheckpointInfo> CreateCheckpointAsync(string sessionId, JsonElement value, CheckpointInfo? parent = null) => inner.CreateCheckpointAsync(sessionId, value, parent);

        public ValueTask<IEnumerable<CheckpointInfo>> RetrieveIndexAsync(string sessionId, CheckpointInfo? withParent = null) => inner.RetrieveIndexAsync(sessionId, withParent);

        public async ValueTask<JsonElement> RetrieveCheckpointAsync(string sessionId, CheckpointInfo key) => owner.Read(key, await inner.RetrieveCheckpointAsync(sessionId, key));
    }
}
