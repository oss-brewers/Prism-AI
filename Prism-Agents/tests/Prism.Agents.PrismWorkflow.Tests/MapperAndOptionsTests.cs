using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Prism.Agents.Audit;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Core;
using ApprovalDecision = Prism.Agents.Hosting.ApprovalDecision;

namespace Prism.Agents.PrismWorkflow.Tests;

/// <summary>WP-4.3: the mapping of an instance's stored events to the run's (design 08, section 3.6).</summary>
[Trait("Category", "Unit")]
public sealed class PrismWorkflowEventMapperTests
{
    private static readonly RunRecord Record = new()
    {
        Tenant = new TenantId("tenant-wf"),
        Id = new RunId("run-1"),
        RootRun = new RunId("run-1"),
        Session = new SessionId("session-1"),
        AgentName = "support",
        AgentVersion = "v1",
        ConfigHash = "c0ffee",
        Limits = RunLimits.Default,
        StatusAt = DateTimeOffset.UnixEpoch,
        CreatedAt = DateTimeOffset.UnixEpoch,
    };

    private long _sequence;

    private EventEnvelope Stored(string type, object payload) => new()
    {
        InstanceId = "i-1",
        Sequence = ++_sequence,
        EventType = type,
        PayloadJson = payload is string text ? text : JsonSerializer.Serialize(payload),
        OccurredAt = DateTimeOffset.UnixEpoch.AddSeconds(_sequence),
    };

    private static string View(string request, string run = "run-1") => JsonSerializer.Serialize(new ApprovalRequestView { RequestId = request, Run = run, Agent = "support", Step = 2, Tool = "refund", CallId = "c" },
        RunEventJson.Options);

    [Fact]
    public void Approvals_map_with_their_request_and_an_expiry_by_its_action()
    {
        var mapper = new PrismWorkflowEventMapper(Record);
        var mapped = new List<RunHostEvent?>
        {
            mapper.Map(Stored("workflow.started", new { resumed = false })),
            mapper.Map(Stored("workflow.started", new { resumed = true })),
            mapper.Map(Stored("approval.requested", new { approvalId = "a1", proposedInput = View("run-1/2/c1"), assignees = new[] { "alice" }, expiresAt = DateTimeOffset.UnixEpoch.AddHours(1) })),
            mapper.Map(Stored("approval.requested", new { approvalId = "a2", proposedInput = View("run-1/2/c2") })),
            mapper.Map(Stored("approval.requested", new { approvalId = "a3", proposedInput = View("run-1/2/c3") })),
            mapper.Map(Stored("approval.requested", new { approvalId = "a4", proposedInput = View("run-1/2/c4") })),
            mapper.Map(Stored("approval.requested", new { approvalId = "other", proposedInput = View("run-9/2/c1", "run-9") })),
            mapper.Map(Stored("approval.requested", new { approvalId = "bad", proposedInput = "not json" })),
            mapper.Map(Stored("approval.decided", new { approvalId = "a1", state = "Pending", deciderId = "alice" })),
            mapper.Map(Stored("approval.decided", new { approvalId = "a1", state = "Approved", deciderId = "alice" })),
            mapper.Map(Stored("approval.expired", new { approvalId = "a2", onExpiry = "Reject" })),
            mapper.Map(Stored("approval.expired", new { approvalId = "a3", onExpiry = "AutoApprove" })),
            mapper.Map(Stored("approval.expired", new { approvalId = "a4", onExpiry = "Escalate" })),
            mapper.Map(Stored("approval.expired", new { approvalId = "a4", onExpiry = "DeadStop" })),
            mapper.Map(Stored("approval.decided", new { approvalId = "unknown", state = "Approved" })),
            mapper.Map(Stored("superstep.completed", new { })),
        };

        var events = mapped.Where(e => e is not null).Select(e => e!.Event).ToList();
        events[0].Should().BeOfType<RunStartedEvent>().Which.AgentVersion.Should().Be("v1");
        events.OfType<ApprovalRequestedEvent>().Select(e => e.RequestId).Should().Equal("run-1/2/c1", "run-1/2/c2", "run-1/2/c3", "run-1/2/c4");
        events.OfType<ApprovalRequestedEvent>().First().Approvers.Should().Equal("alice");
        events.OfType<ApprovalDecidedEvent>().Select(e => (e.RequestId, e.Decision, e.DecidedBy)).Should().Equal(
            ("run-1/2/c1", ApprovalDecision.Approved, "alice"), ("run-1/2/c2", ApprovalDecision.Expired, "system:expiry"),
            ("run-1/2/c3", ApprovalDecision.Approved, "system:expiry"), ("run-1/2/c4", ApprovalDecision.Expired, "system:expiry"));
        mapper.Sequence.Should().Be(events.Count);
        mapper.InstanceSequence.Should().Be(_sequence);
        events.Select(e => e.Sequence).Should().Equal(Enumerable.Range(1, events.Count).Select(i => (long)i));
    }

    [Fact]
    public void An_end_is_mapped_once_and_the_hosts_end_only_when_the_engine_wrote_none()
    {
        var cancelled = new PrismWorkflowEventMapper(Record);
        cancelled.Map(Stored("instance.suspended", new { reason = "operator" }))!.Event.Should().BeOfType<RunSuspendedEvent>().Which.Reason.Should().Be("operator");
        cancelled.Map(Stored("instance.resumed", new { reason = "back" }))!.Event.Should().BeOfType<RunResumedEvent>();
        cancelled.Map(Stored("instance.cancelled", new { reason = "gone" }))!.Event.Should().BeOfType<RunEndedEvent>().Which.Status.Should().Be(RunStatus.Cancelled);
        cancelled.Map(Stored("workflow.terminated", new { status = "Cancelled" })).Should().BeNull("an end is mapped once");
        cancelled.Ended.Should().BeTrue();

        var failed = new PrismWorkflowEventMapper(Record);
        failed.Map(Stored("workflow.terminated", new { status = "Completed" })).Should().BeNull("the engine emits a completion itself");
        failed.Map(Stored("workflow.terminated", new { status = "Unknown" })).Should().BeNull();
        var end = failed.Map(Stored("workflow.terminated", new { status = "DeadStopped", reason = "WorkflowVersionUnavailable" }))!.Event.Should().BeOfType<RunEndedEvent>().Subject;
        end.Reason.Should().Be(RunEndReason.AgentVersionUnavailable);
        failed.Map(Stored("workflow.terminated", new { status = "Failed" })).Should().BeNull();
    }

    [Fact]
    public void What_the_turn_emitted_maps_back_and_what_is_not_the_runs_maps_to_nothing()
    {
        var mapper = new PrismWorkflowEventMapper(Record);
        var step = new StepStartedEvent { Run = Record.Id, RootRun = Record.Id, Agent = "support", Step = 0, At = DateTimeOffset.UnixEpoch };
        var model = new ModelCompletedEvent { Run = Record.Id, RootRun = Record.Id, Agent = "support", Step = 0, At = DateTimeOffset.UnixEpoch, Usage = StepUsage.Unknown, Model = "m" };
        var delta = new ContentDeltaEvent { Run = Record.Id, RootRun = Record.Id, Agent = "support", Step = 0, At = DateTimeOffset.UnixEpoch, Text = "Hi" };

        mapper.Map(Stored("custom.step.started", RunEventJson.Serialize(step).GetRawText()))!.Event.Should().BeOfType<StepStartedEvent>();
        mapper.Map(Stored("llm.completed", new { runEvent = RunEventJson.Serialize(model) }))!.Event.Should().BeOfType<ModelCompletedEvent>().Which.Model.Should().Be("m");
        mapper.Map(Stored("custom.unknown.kind", new { type = "unknown.kind" })).Should().BeNull();
        mapper.Map(Stored("custom.broken", "{not json")).Should().BeNull();
        mapper.Map(Stored("llm.completed", new { model = "someone else's" })).Should().BeNull();
        mapper.Map(Stored("request.pending", new { requestId = "p1", portId = "elsewhere" })).Should().BeNull();
        mapper.Map(Stored("request.answered", new { requestId = "p1" })).Should().BeNull();
        mapper.Map(_sequence == 0 ? null! : new EventEnvelope { InstanceId = "i-1", Sequence = 1, EventType = "custom.step.started", PayloadJson = "{}", OccurredAt = DateTimeOffset.UnixEpoch })
            .Should().BeNull("an event read before is not mapped twice");
        var live = mapper.Map(new EventEnvelope
        {
            InstanceId = "i-1",
            Sequence = 0,
            EventType = "llm.delta",
            PayloadJson = JsonSerializer.Serialize(new { runEvent = RunEventJson.Serialize(delta) }),
            OccurredAt = DateTimeOffset.UnixEpoch,
            Delivery = EventDeliveryMode.StreamOnly
        })!;
        live.Sequence.Should().Be(0);
        live.Event.Should().BeOfType<ContentDeltaEvent>().Which.Text.Should().Be("Hi");
        mapper.MapTransient(Stored("custom.step.started", "{}")).Should().BeNull();
        RunEventJson.Deserialize(JsonElement.Parse("[]")).Should().BeNull();
        RunEventJson.Deserialize(JsonElement.Parse("""{"type":"step.started","run":5}""")).Should().BeNull();
        RunEventJson.IsKnown("run.completed").Should().BeTrue();
    }
}

/// <summary>WP-4.1: the settings of the host are checked at start-up, each error naming its key and fix.</summary>
[Trait("Category", "Unit")]
public sealed class PrismWorkflowRunHostOptionsTests
{
    [Fact]
    public void Every_setting_out_of_range_is_named_with_its_fix()
    {
        var result = new PrismWorkflowRunHostOptionsValidator().Validate(null, new PrismWorkflowRunHostOptions
        {
            MaxAttempts = 0,
            DrainGrace = TimeSpan.Zero,
            ProjectionSweepInterval = TimeSpan.Zero,
            VersionGrace = TimeSpan.Zero,
            VersionReportInterval = TimeSpan.FromMinutes(1),
            HostInstance = " ",
        });

        result.Failed.Should().BeTrue();
        result.Failures.Should().HaveCount(6);
        result.FailureMessage.Should().Contain("Prism:Agents:RunHost:PrismWorkflow:MaxAttempts").And.Contain("Prism:Agents:RunHost:VersionGrace").And.Contain("HostInstance");
        new PrismWorkflowRunHostOptionsValidator().Validate(null, new PrismWorkflowRunHostOptions()).Should().Be(ValidateOptionsResult.Success);
    }
}

/// <summary>WP-4.1: Prism AI Workflow's audit actions in the one trail (design 09, section 8).</summary>
[Trait("Category", "Unit")]
public sealed class SuiteAuditStoreTests
{
    [Theory]
    [InlineData("approval.approve", AuditActions.ApprovalDecision, AuditOutcomes.Succeeded)]
    [InlineData("approval.approvewithmodification", AuditActions.ApprovalDecision, AuditOutcomes.Succeeded)]
    [InlineData("approval.reject", AuditActions.ApprovalDecision, AuditOutcomes.Denied)]
    [InlineData("approval.refused", AuditActions.ApprovalDecisionRefused, AuditOutcomes.Denied)]
    [InlineData("instance.erased", AuditActions.DataDelete, AuditOutcomes.Succeeded)]
    [InlineData("tenant.erased", AuditActions.DataDelete, AuditOutcomes.Succeeded)]
    public void Each_action_of_Prism_AI_Workflow_maps_to_the_suites(string action, string expected, string outcome)
    {
        var mapped = SuiteAuditStore.Map(new AuditEntry { Action = action, ActorId = "alice", OccurredAt = DateTimeOffset.UnixEpoch })!.Value;
        mapped.Action.Should().Be(expected);
        mapped.Outcome.Should().Be(outcome);
    }

    [Fact]
    public async Task A_control_action_is_kept_by_Prism_AI_Workflow_alone_and_a_failing_trail_never_throws()
    {
        var inner = new Prism.Workflows.Persistence.InMemoryAuditStore();
        var writer = Substitute.For<IAuditWriter>();
        writer.WriteAsync(default, null!, default).ReturnsForAnyArgs<ValueTask<AuditRecord>>(_ => throw new InvalidOperationException("the trail is down"));
        var services = new Microsoft.Extensions.DependencyInjection.ServiceCollection()
            .AddSingleton(writer).AddSingleton<IInstanceStore>(new Prism.Workflows.Persistence.InMemoryInstanceStore()).BuildServiceProvider();
        var store = new SuiteAuditStore(inner, services);

        SuiteAuditStore.Map(new AuditEntry { Action = "instance.cancel", ActorId = "x", OccurredAt = DateTimeOffset.UnixEpoch }).Should().BeNull();
        await store.WriteAsync(new AuditEntry { Action = "instance.cancel", ActorId = "x", TenantId = "t", OccurredAt = DateTimeOffset.UnixEpoch }, default);
        await store.WriteAsync(new AuditEntry { Action = "approval.approve", ActorId = "alice", TenantId = "t", InstanceId = "missing", ApprovalId = "a1", OccurredAt = DateTimeOffset.UnixEpoch }, default);

        (await store.QueryAsync(null, 10, default)).Select(e => e.Action).Should().Equal("instance.cancel", "approval.approve");
        await writer.ReceivedWithAnyArgs(3).WriteAsync(default, null!, default);
        (await store.DeleteForTenantAsync("t", default)).Should().Be(2);
    }
}
