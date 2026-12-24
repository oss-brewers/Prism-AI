using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Microsoft.Agents.AI.Workflows.Checkpointing;
using Microsoft.Extensions.DependencyInjection;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Testing;
using Prism.Gateway.Testing;
using CheckpointInfo = Microsoft.Agents.AI.Workflows.CheckpointInfo;
using InstanceStatus = Prism.Workflows.Abstractions.InstanceStatus;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.2's <c>CorruptCheckpointTests</c>, built in WP-4.13 (design 08, section 3.4; design 13, section 10, "Bad checkpoint"; STA-9): a
/// checkpoint that is truncated, of the wrong type, or fails its integrity check is reported, and the run resumes from the previous checkpoint,
/// which the journal makes a replay: the approved call runs once and the model is asked nothing again. When the previous one cannot be read
/// either, the run ends as <c>HostFailed</c> with <c>checkpoint.corrupt</c>, at once and without a retry. None loops. The same cases run on
/// PostgreSQL in <c>Prism.Agents.DurabilityTests</c>.</summary>
[Trait("Category", "Component")]
public sealed class CorruptCheckpointTests
{
    private static readonly System.Security.Claims.ClaimsPrincipal Lead = Callers.Of("lead");

    public static TheoryData<CheckpointDamage> Damages => [CheckpointDamage.Truncated, CheckpointDamage.WrongType, CheckpointDamage.FailsIntegrity];

    [Theory]
    [MemberData(nameof(Damages))]
    public async Task A_damaged_checkpoint_falls_back_to_the_previous_one_and_the_journal_replays_nothing(CheckpointDamage damage)
    {
        var damaging = new DamagingCheckpointStore();
        await using var rig = await RigAsync(damaging);
        var handle = await rig.StartRunAsync();
        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();
        var (latest, previous) = await LatestAsync(rig, handle.Id);
        damaging.Damage(latest, damage);

        await rig.Control.DecideAsync(Lead, handle.Id, request.RequestId, ApprovalOutcome.Approve("lead"), Runs.Ct);

        var result = await rig.ResultAsync(handle);
        (result.Status, result.Output).Should().Be((RunStatus.Completed, "Done."));
        rig.Find.Calls.Should().ContainSingle("the step committed after the previous checkpoint is replayed from the journal");
        rig.Refund.Calls.Should().ContainSingle("the approved call runs once");
        damaging.Reads(latest).Should().Be(1, "the damaged checkpoint is read once, and not in a loop");
        damaging.Reads(previous).Should().Be(1);
        (await Runs.InstanceAsync(rig.Stores, handle.Id)).AttemptCount.Should().Be(0, "the fall-back costs the instance no attempt");
    }

    [Theory]
    [MemberData(nameof(Damages))]
    public async Task When_the_previous_checkpoint_is_damaged_too_the_run_ends_with_checkpoint_corrupt_at_once(CheckpointDamage damage)
    {
        var damaging = new DamagingCheckpointStore();
        await using var rig = await RigAsync(damaging);
        var handle = await rig.StartRunAsync();
        var request = (await rig.ParkedAsync(handle.Id)).Pending.Single();
        var (latest, previous) = await LatestAsync(rig, handle.Id);
        damaging.Damage(latest, damage);
        damaging.Damage(previous, CheckpointDamage.FailsIntegrity);

        await rig.Control.DecideAsync(Lead, handle.Id, request.RequestId, ApprovalOutcome.Approve("lead"), Runs.Ct);

        (await Runs.EndedAsync(rig.Host, handle.Id)).Status.Should().Be(RunStatus.Failed);
        var record = await Runs.UntilAsync(() => rig.Process.Services.GetRequiredService<IRunStore>().GetAsync(Runs.Tenant, handle.Id, Runs.Ct).AsTask(), r => r!.IsTerminal);
        (record!.EndReason, record.Error!.Code).Should().Be((RunEndReason.HostFailed, AgentErrorCodes.CheckpointCorrupt));
        record.Error.Message.Should().Contain(latest, "the error names the checkpoint").And.Contain(previous);
        var ended = await Runs.InstanceAsync(rig.Stores, handle.Id);
        (ended.Status, ended.AttemptCount).Should().Be((InstanceStatus.DeadStopped, 0), "a checkpoint that cannot be read is dead-stopped, not retried");
        rig.Refund.Calls.Should().BeEmpty();
        damaging.Reads(latest).Should().Be(1, "none loops");
    }

    [Fact]
    public void The_envelope_holds_the_payload_and_its_hash_and_a_changed_payload_fails_the_check()
    {
        var payload = JsonElement.Parse("""{"superstep":3,"queued":{"turn":["signal"]}}""");

        var sealedOne = CorruptCheckpointHandler.Seal(payload);

        sealedOne.GetProperty(CorruptCheckpointHandler.EnvelopeProperty).GetInt32().Should().Be(1);
        CorruptCheckpointHandler.Open(sealedOne).Should().Match<(JsonElement Payload, string? Problem)>(o => o.Problem == null && o.Payload.GetProperty("superstep").GetInt32() == 3);
        CorruptCheckpointHandler.Open(DamagingCheckpointStore.Alter(sealedOne)).Problem.Should().Contain("integrity");
        CorruptCheckpointHandler.Open(JsonElement.Parse("[1]")).Problem.Should().Contain("array");
        CorruptCheckpointHandler.Open(JsonElement.Parse("""{"prismAgentsCheckpoint":2,"sha256":"x","payload":{}}""")).Problem.Should().Contain("format");
        CorruptCheckpointHandler.Open(JsonElement.Parse("""{"prismAgentsCheckpoint":1}""")).Problem.Should().Contain("no payload");
        CorruptCheckpointHandler.Open(payload).Should().Match<(JsonElement Payload, string? Problem)>(o => o.Problem == null, "a checkpoint written without the envelope is read as it is");
    }

    // The checkpoint the parked instance resumes from, and the one before it.
    private static async Task<(string Latest, string Previous)> LatestAsync(AgentRig rig, RunId run)
    {
        var instance = await Runs.InstanceAsync(rig.Stores, run);
        var ids = rig.Stores.Checkpoints.Describe(instance.InstanceId).Select(c => c.CheckpointId).ToList();
        var at = ids.IndexOf(instance.LatestCheckpointId!);
        at.Should().BeGreaterThan(0, "the run parks at its second step, after a checkpoint of its first");
        return (ids[at], ids[at - 1]);
    }

    // An agent that looks an order up, then asks to refund it, which waits for an approval: the run parks at its second step.
    private static Task<AgentRig> RigAsync(DamagingCheckpointStore damaging) =>
        AgentRig.StartAsync([ScriptedSteps.ToolCall("find_order", new { number = "42" }, "c0"), ScriptedSteps.ToolCall("refund_order", new { number = "42" }, "c1"),
                ScriptedSteps.Answer("Done.")],
            a => a.RequireApproval(r => r.ForTool("refund_order").AssignTo("user:lead")),
            o =>
            {
                var previous = o.Workflow;
                o.Workflow = host =>
                {
                    previous?.Invoke(host);
                    host.ConfigureServices(s => s.AddSingleton<ICheckpointStore<JsonElement>>(sp => damaging.Over(sp.GetRequiredService<Prism.Workflows.Persistence.OverflowCheckpointStore>())));
                };
            });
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

    /// <summary>The checkpoint with a property added to its payload, its hash unchanged.</summary>
    public static JsonElement Alter(JsonElement stored)
    {
        var node = System.Text.Json.Nodes.JsonNode.Parse(stored.GetRawText())!;
        node[CorruptCheckpointHandler.PayloadProperty]!["tampered"] = true;
        return JsonElement.Parse(node.ToJsonString());
    }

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
                return Alter(stored);
        }
    }

    private sealed class Store(DamagingCheckpointStore owner, ICheckpointStore<JsonElement> inner) : ICheckpointStore<JsonElement>
    {
        public ValueTask<CheckpointInfo> CreateCheckpointAsync(string sessionId, JsonElement value, CheckpointInfo? parent = null) => inner.CreateCheckpointAsync(sessionId, value, parent);

        public ValueTask<IEnumerable<CheckpointInfo>> RetrieveIndexAsync(string sessionId, CheckpointInfo? withParent = null) => inner.RetrieveIndexAsync(sessionId, withParent);

        public async ValueTask<JsonElement> RetrieveCheckpointAsync(string sessionId, CheckpointInfo key) => owner.Read(key, await inner.RetrieveCheckpointAsync(sessionId, key));
    }
}
