using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.DurabilityTests.Scenarios;
using Prism.Agents.Runs;

namespace Prism.Agents.DurabilityTests;

/// <summary>Release criterion 5 (design 13, sections 10 and 13): <see cref="CrashAtEveryWriteTests"/> against the Prism AI Workflow host on
/// PostgreSQL, with two host processes, each with its own connections to one database, Prism AI Workflow's PostgreSQL stores and messaging
/// registered through the host's <c>ConfigureServices</c>. Every reference scenario, every write, a kill before it and after it.</summary>
[Trait("Category", "Integration")]
[Collection(PostgresCollection.Name)]
public sealed class PostgreSqlCrashAtEveryWriteTests(PostgresServer server)
{
    public static TheoryData<string> Scenarios => [.. ReferenceScenarios.All];

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Every_write_of_the_scenario_survives_a_kill_before_and_after_it_on_PostgreSQL(string scenario)
    {
        var ct = TestContext.Current.CancellationToken;

        var clean = await WriteEnumerator.CleanAsync(server.NewBackendAsync, scenario, ct);

        clean.Root.Status.Should().Be(RunStatus.Completed, $"the scenario runs to its end without a fault ({clean.Root.Error?.Code}: {clean.Root.Error?.Message})");
        clean.Points.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Should().Equal(WriteEnumerator.Committed(scenario).Order(StringComparer.Ordinal),
            "the writes on PostgreSQL are those of the in-memory stores, committed in " + WriteEnumerator.ListFile);
        var failures = await WriteEnumerator.CrashAtEveryWriteAsync(server.NewBackendAsync, scenario, clean, parallel: 4, ct);

        failures.Should().BeEmpty();
    }
}

/// <summary>The replay table of design 04, section 5.4 (plan 05, WP-4.13, adds to WP-1.5), driven by killing a host process at each write of a
/// step whose state-changing call waits for an approval: a response lost before T1 is asked for again and one journalled is not; the decision
/// (T2) is applied once; a call started (T3) and not yet run runs once, in its second attempt; a call that ran and whose result was not recorded
/// (T4) runs again, with the same call id; a step whose commit (T5) was lost is committed from the journal without asking the model or running
/// the call again. On PostgreSQL in <see cref="StepReplayTests"/>, on the in-memory stores in <see cref="InMemoryStepReplayTests"/>.</summary>
public abstract class StepReplayCases
{
    public static TheoryData<string, bool, int, int> Table => new()
    {
        // The write, whether the kill comes before it, the model calls and the refunds of the whole run.
        { "T1 root step 0", true, 3, 1 },
        { "T1 root step 0", false, 2, 1 },
        { "T2 root step 0", true, 2, 1 },
        { "T2 root step 0", false, 2, 1 },
        { "T3 root step 0 c1", true, 2, 1 },
        { "T3 root step 0 c1", false, 2, 1 },
        { "T4 root step 0 c1", true, 2, 2 },
        { "T4 root step 0 c1", false, 2, 1 },
        { "T5 root step 0", true, 2, 1 },
        { "T5 root step 0", false, 2, 1 },
    };

    protected abstract Task<DurableBackend> BackendAsync();

    [Theory]
    [MemberData(nameof(Table))]
    public async Task A_step_killed_at_a_write_is_replayed_as_the_replay_table_says(string write, bool before, int modelCalls, int refunds)
    {
        var ct = TestContext.Current.CancellationToken;

        var outcome = await ScenarioRunner.RunAsync(await BackendAsync(), ReferenceScenarios.Approval, new FaultPlan { At = write, Before = before }, ct);

        outcome.KilledOn.Should().NotBeNull("the process was killed at the write");
        (outcome.Root.Status, outcome.Root.Output).Should().Be((RunStatus.Completed, "Order 42 is refunded."));
        outcome.ModelCalls.Should().Be(modelCalls);
        outcome.Effects.Where(e => e.Tool == "refund_order").Should().HaveCount(refunds).And.OnlyContain(e => e.CallId == "c1");
        outcome.Approvals.Should().ContainSingle().Which.Decisions.Should().Be(1, "the decision is applied once");
        outcome.Points.Count(p => p == "T5 root step 0").Should().Be(1, "the step is committed once");
    }
}

/// <summary>The replay table driven by process kills on PostgreSQL (plan 05, WP-4.13).</summary>
[Trait("Category", "Integration")]
[Collection(PostgresCollection.Name)]
public sealed class StepReplayTests(PostgresServer server) : StepReplayCases
{
    protected override Task<DurableBackend> BackendAsync() => server.NewBackendAsync();
}

/// <summary>The replay table driven by process kills on the in-memory stores.</summary>
[Trait("Category", "Durability")]
public sealed class InMemoryStepReplayTests : StepReplayCases
{
    protected override Task<DurableBackend> BackendAsync() => Task.FromResult<DurableBackend>(new InMemoryBackend());
}
