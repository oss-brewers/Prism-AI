using AwesomeAssertions;
using Prism.Agents.Audit;
using Prism.Agents.Storage;

namespace Prism.Agents.Tests.Audit;

/// <summary>WP-3.8, <c>AuditCoverageTests</c> (design 09, section 8.1; SEC-7): the list of audited actions is the committed table of design 09,
/// which the test reads, and each action that the runtime performs produces one record with the fields the design lists. An action no work
/// package performs yet is listed with the work package that will (<see cref="AuditScenes.Waiting"/>).</summary>
[Trait("Category", "Component")]
public sealed class AuditCoverageTests
{
    private static readonly string[] Outcomes = [AuditOutcomes.Succeeded, AuditOutcomes.Failed, AuditOutcomes.Denied];
    private static readonly string[] ActorKinds = [AuditActorKinds.User, AuditActorKinds.Agent, AuditActorKinds.Service, AuditActorKinds.System];

    // An action whose scene is in another project's tests (AuditScenes.Waiting) is not a case here, so that no case is skipped (WP-9.7: the
    // release check fails on a skipped test).
    public static TheoryData<string> Actions => [.. AuditActions.All.Where(a => !AuditScenes.Waiting.ContainsKey(a))];

    [Fact]
    public void The_actions_are_the_table_of_design_09()
    {
        var table = AuditScenes.DesignTable();
        table.Should().NotBeEmpty("the design's table is read from the document");
        AuditActions.All.Except([AuditActions.TenantUnresolved]).Should().Equal(table, "the actions are design 09's table, in its order");
    }

    [Fact]
    public void Every_action_has_a_scene_or_waits_for_its_work_package_and_not_both()
    {
        foreach (var action in AuditActions.All)
        {
            (AuditScenes.Scenes.ContainsKey(action) ^ AuditScenes.Waiting.ContainsKey(action)).Should().BeTrue($"'{action}' has a scene or is waiting, and not both");
        }

        AuditScenes.Scenes.Keys.Concat(AuditScenes.Waiting.Keys).Should().BeSubsetOf(AuditActions.All);
    }

    [Theory]
    [MemberData(nameof(Actions))]
    public async Task Each_action_produces_one_record_with_the_fields_the_design_lists(string action)
    {
        var records = await AuditScenes.Scenes[action]();
        var record = records.Where(r => r.Action == action).Should().ContainSingle($"the action '{action}' is audited once").Which;
        record.Tenant.Value.Should().NotBeNullOrEmpty();
        record.ActorKind.Should().BeOneOf(ActorKinds);
        record.ActorId.Should().NotBeNullOrWhiteSpace();
        record.TargetKind.Should().NotBeNullOrWhiteSpace();
        record.TargetId.Should().NotBeNullOrWhiteSpace();
        record.Outcome.Should().BeOneOf(Outcomes);
        record.At.Offset.Should().Be(TimeSpan.Zero, "the time is in UTC");
        record.Hash.Should().Be(AuditHash.Compute(record));
        if (action.StartsWith("tool.", StringComparison.Ordinal) || action.StartsWith("run.", StringComparison.Ordinal))
        {
            record.Run.Should().NotBeNull("a record of a run's action names the run");
        }

        if (action is AuditActions.ToolCall or AuditActions.ToolDenied)
        {
            record.Details.Should().ContainKeys("step", "call_id", "risk", "arguments_sha256");
            record.Details["arguments_sha256"].Should().MatchRegex("^[0-9a-f]{64}$");
        }

        if (action == AuditActions.ToolCall)
        {
            record.Details.Should().ContainKeys("attempt", "result_sha256");
        }

        if (action == AuditActions.ToolDenied)
        {
            (record.Outcome, record.TargetId, record.Details["code"]).Should().Be((AuditOutcomes.Denied, "drop_tables", AgentErrorCodes.ToolNotAvailable));
        }
    }
}
