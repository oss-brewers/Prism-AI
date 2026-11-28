using System.Text.Json;
using PrismRag.Abstractions.Agents;
using PrismRag.SharedKernel.Ids;

namespace PrismRag.Abstractions.Tests.Agents;

[Trait("Category", "Unit")]
public sealed class WorkflowHostContractTests
{
    private static readonly WorkflowRef _reference = new("agent-1", "hash-1", RunKind.Agent);

    public static TheoryData<string> Kinds => [.. HostEventKinds.All];

    [Theory]
    [MemberData(nameof(Kinds))]
    public void A_host_event__round_trips_through_json_for_every_kind(string kind)
    {
        var hostEvent = new HostEvent(RunId.New(), 7, new DateTimeOffset(2026, 11, 27, 10, 0, 0, TimeSpan.Zero), kind, "executor-1", JsonSerializer.SerializeToElement(new { text = "é", count = 2 }));

        var json = HostEventSerializer.Serialize(hostEvent);
        var read = HostEventSerializer.Deserialize(json);

        read.Should().BeEquivalentTo(hostEvent, options => options.Excluding(e => e.Payload));
        read.Payload.GetRawText().Should().Be(hostEvent.Payload.GetRawText());
        json.Should().Contain("\"kind\":").And.Contain("\"sequence\":7");
    }

    [Fact]
    public void An_unknown_kind__is_kept_not_dropped__and_null_is_refused()
    {
        var hostEvent = new HostEvent(RunId.New(), 1, DateTimeOffset.UnixEpoch, "future.kind", null, JsonSerializer.SerializeToElement(new { }));

        HostEventSerializer.Deserialize(HostEventSerializer.Serialize(hostEvent)).Kind.Should().Be("future.kind");
        FluentActions.Invoking(() => HostEventSerializer.Deserialize("null")).Should().Throw<JsonException>();
        HostEventKinds.All.Should().OnlyHaveUniqueItems().And.HaveCount(15);
    }

    [Fact]
    public void A_workflow_reference__is_equal_by_value()
    {
        _reference.Should().Be(new WorkflowRef("agent-1", "hash-1", RunKind.Agent));
        _reference.Should().NotBe(_reference with { VersionHash = "hash-2" });
        _reference.Should().NotBe(_reference with { Kind = RunKind.Pipeline });
    }

    [Fact]
    public void A_start_request__keeps_what_it_is_given__and_rejects_an_empty_run_workspace_or_reference()
    {
        var run = RunId.New();
        var workspace = WorkspaceId.New();
        var input = JsonSerializer.SerializeToElement(new { question = "why" });

        var request = new HostStartRequest(run, workspace, _reference, input, HostStartMode.Detached);

        request.Should().BeEquivalentTo(new { Run = run, Workspace = workspace, Workflow = _reference, Mode = HostStartMode.Detached }, options => options.ExcludingMissingMembers());
        request.Input.GetProperty("question").GetString().Should().Be("why");
        FluentActions.Invoking(() => new HostStartRequest(default, workspace, _reference, input, HostStartMode.Interactive)).Should().Throw<ArgumentException>().WithParameterName("run");
        FluentActions.Invoking(() => new HostStartRequest(run, default, _reference, input, HostStartMode.Interactive)).Should().Throw<ArgumentException>().WithParameterName("workspace");
        FluentActions.Invoking(() => new HostStartRequest(run, workspace, _reference with { DefinitionId = " " }, input, HostStartMode.Interactive)).Should().Throw<ArgumentException>().WithParameterName("workflow");
        FluentActions.Invoking(() => new HostStartRequest(run, workspace, null!, input, HostStartMode.Interactive)).Should().Throw<ArgumentNullException>();
    }

    [Theory]
    [InlineData(HostRunStatus.Pending, false)]
    [InlineData(HostRunStatus.Running, false)]
    [InlineData(HostRunStatus.Suspended, true)]
    [InlineData(HostRunStatus.Completed, true)]
    [InlineData(HostRunStatus.Failed, true)]
    [InlineData(HostRunStatus.Cancelled, true)]
    public void A_run__rests_when_suspended_or_finished(HostRunStatus status, bool resting) =>
        new HostRunState(RunId.New(), WorkspaceId.New(), status, 0, []).IsResting.Should().Be(resting);
}
