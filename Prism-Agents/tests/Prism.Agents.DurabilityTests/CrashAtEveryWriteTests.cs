using Prism.Agents.DurabilityTests.Rig;
using Prism.Agents.DurabilityTests.Scenarios;
using Prism.Agents.Runs;

namespace Prism.Agents.DurabilityTests;

/// <summary>Exit criteria 1 and 2 of phase 4 on the Prism AI Workflow host (plan 05, WP-4.13; design 13, section 10, "Crash at every write";
/// STA-2, STA-13, STA-14, NFR-REL-1), with two host processes over Prism AI Workflow's and Prism-Agents' in-memory stores: for every reference
/// scenario and every write of it (T1 to T5 of each step of each run of the tree, a child's creation, and each checkpoint of the instance), the
/// process that makes the write is killed just before it and, in a second case, just after it is durable; the other process resumes the run.
/// The resumed run reaches the same result and end reason; no side effect is repeated, other than a call that was running when its process was
/// killed, which runs again once with the same call id; the journal has no duplicate step; the audit chain verifies; no approval is lost or
/// applied twice. The writes are the committed list. WP-7.2's and WP-7.3's delegation and handoff scenarios run here on the durable host. The
/// same cases run on PostgreSQL in <c>PostgreSqlCrashAtEveryWriteTests</c>.</summary>
[Trait("Category", "Durability")]
public sealed class CrashAtEveryWriteTests
{
    public static TheoryData<string> Scenarios => [.. ReferenceScenarios.All];

    [Theory]
    [MemberData(nameof(Scenarios))]
    public async Task Every_write_of_the_scenario_survives_a_kill_before_and_after_it(string scenario)
    {
        var ct = TestContext.Current.CancellationToken;
        static Task<DurableBackend> Backend() => Task.FromResult<DurableBackend>(new InMemoryBackend());

        var clean = await WriteEnumerator.CleanAsync(Backend, scenario, ct);
        var again = await WriteEnumerator.CleanAsync(Backend, scenario, ct);

        clean.Root.Status.Should().Be(RunStatus.Completed, $"the scenario runs to its end without a fault ({clean.Root.Error?.Code}: {clean.Root.Error?.Message})");
        again.Points.Order(StringComparer.Ordinal).Should().Equal(clean.Points.Order(StringComparer.Ordinal), "the writes of a scenario are the same every time");
        if (WriteEnumerator.Updating)
        {
            WriteEnumerator.Update(scenario, clean.Points);
        }
        else
        {
            clean.Points.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).Should().Equal(WriteEnumerator.Committed(scenario).Order(StringComparer.Ordinal),
                $"the writes of '{ReferenceScenarios.ShortName(scenario)}' are those committed in {WriteEnumerator.ListFile}; a new write needs a review of the list (PRISM_AGENTS_UPDATE_WRITES=1)");
        }

        var failures = await WriteEnumerator.CrashAtEveryWriteAsync(Backend, scenario, clean, parallel: 6, ct);

        failures.Should().BeEmpty();
    }
}
