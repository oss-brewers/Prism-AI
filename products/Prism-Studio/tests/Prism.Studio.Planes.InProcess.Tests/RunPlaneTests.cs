using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Prism.Studio.Planes;
using Prism.Studio.Planes.InProcess;
using Prism.Workflows.Abstractions;
using Prism.Workflows.Api;
using Prism.Workflows.Core;
using StudioApprovalDecision = Prism.Studio.Planes.ApprovalDecision;
using WorkflowApprovalRequest = Prism.Workflows.Abstractions.ApprovalRequest;

namespace Prism.Studio.Planes.InProcess.Tests;

/// <summary>The run plane over substituted Prism AI Workflow services: every call under the workspace as the tenant, every refusal a result kind
/// turned into Studio's error.</summary>
public sealed class RunPlaneTests
{
    private readonly IInstanceLauncher _launcher = Substitute.For<IInstanceLauncher>();
    private readonly IInstanceControl _control = Substitute.For<IInstanceControl>();
    private readonly IApprovalService _approvals = Substitute.For<IApprovalService>();
    private readonly IApprovalStore _approvalStore = Substitute.For<IApprovalStore>();
    private readonly IInstanceStore _instances = Substitute.For<IInstanceStore>();
    private readonly IEventStore _events = Substitute.For<IEventStore>();
    private readonly IInstanceEraser _eraser = Substitute.For<IInstanceEraser>();
    private readonly IDomainEventPublisher _publisher = Substitute.For<IDomainEventPublisher>();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UnixEpoch);
    private static readonly Principal Ana = new Principal(new WorkspaceId("acme"), "user:ana", PrincipalKind.User)
        .WithPermissions(["prism.workflow.approve", "prism.workflow.erase", "prism.workflow.erase-tenant"]);
    private static readonly Principal Viewer = new(new WorkspaceId("acme"), "user:vic", PrincipalKind.User);
    private static readonly CancellationToken Ct = CancellationToken.None;

    private InProcessRunPlane Plane => new(new WorkflowServices(_launcher, _control, _approvals, _approvalStore, _instances, _events, _eraser, _publisher), _time);

    private static WorkflowInstance Instance(string id = "i1", string tenant = "acme", InstanceStatus status = InstanceStatus.Running) => new()
    {
        InstanceId = id,
        TenantId = tenant,
        WorkflowName = "triage",
        WorkflowVersion = "1",
        Status = status,
        CreatedAt = DateTimeOffset.UnixEpoch,
        UpdatedAt = DateTimeOffset.UnixEpoch,
        IdempotencyKey = "run_1",
        ResultJson = status == InstanceStatus.Completed ? "{\"ok\":true}" : null,
    };

    private static EventEnvelope Event(long sequence, string type, string payload = "{}") =>
        new() { InstanceId = "i1", Sequence = sequence, EventType = type, PayloadJson = payload, OccurredAt = DateTimeOffset.UnixEpoch.AddSeconds(sequence), ExecutorId = "n1" };

    private static WorkflowApprovalRequest Approval(string id, string tenant = "acme") => new()
    {
        ApprovalId = id,
        InstanceId = "i1",
        TenantId = tenant,
        ExecutorId = "n1",
        CreatedAt = DateTimeOffset.UnixEpoch,
        ExpiresAt = DateTimeOffset.UnixEpoch.AddDays(1),
        Assignees = ["group:ops"],
        ProposedInputJson = "{\"amount\":5}",
        State = ApprovalState.Pending,
    };

    private static async IAsyncEnumerable<T> Stream<T>(params T[] items)
    {
        foreach (var item in items)
        {
            await Task.Yield();
            yield return item;
        }
    }

    [Fact]
    public async Task The_plane_says_what_it_is()
    {
        Plane.Component.Should().Be(ComponentPermissions.Workflow);
        Plane.IsAvailable.Should().BeTrue();
        (await Plane.CheckAsync(Ct)).Supported.Should().BeTrue();
    }

    [Fact]
    public async Task A_start_uses_the_run_identifier_as_its_idempotency_key_and_reports_a_duplicate()
    {
        _launcher.StartAsync("triage", "1", Arg.Any<StartInstanceRequest>(), "acme", "run_1", Ct).Returns(new StartResult(StartResultKind.Accepted, Instance()));
        (await Plane.StartAsync(Ana, new FlowRunStart("triage", "1", new RunId("run_1")) { Interactive = true, CorrelationId = "c" }, Ct))
            .Should().Be(new FlowRunStarted("i1", false));
        await _launcher.Received().StartAsync("triage", "1", Arg.Is<StartInstanceRequest>(r => r.ClaimImmediately && r.InitiatorId == "user:ana" && r.CorrelationId == "c"),
            "acme", "run_1", Ct);

        _launcher.StartAsync("triage", "1", Arg.Any<StartInstanceRequest>(), "acme", "run_2", Ct).Returns(new StartResult(StartResultKind.Duplicate, Instance()));
        (await Plane.StartAsync(Ana, new FlowRunStart("triage", "1", new RunId("run_2")), Ct)).Duplicate.Should().BeTrue();
    }

    [Fact]
    public async Task An_unknown_workflow_and_an_invalid_context_are_refusals()
    {
        _launcher.StartAsync("none", "1", Arg.Any<StartInstanceRequest>(), "acme", Arg.Any<string>(), Ct).Returns(new StartResult(StartResultKind.UnknownWorkflow));
        _launcher.StartAsync("triage", "1", Arg.Any<StartInstanceRequest>(), "acme", Arg.Any<string>(), Ct)
            .Returns(new StartResult(StartResultKind.InvalidContext, Errors: new Dictionary<string, string[]> { ["amount"] = ["required"] }));
        await FluentActions.Awaiting(async () => await Plane.StartAsync(Ana, new FlowRunStart("none", "1", new RunId("run_1")), Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Kind == ErrorKind.NotFound);
        var refused = await FluentActions.Awaiting(async () => await Plane.StartAsync(Ana, new FlowRunStart("triage", "1", new RunId("run_1")), Ct)).Should().ThrowAsync<PlaneException>();
        refused.Which.Error.Fields.Should().ContainSingle(f => f.Field == "amount" && f.Message == "required");
    }

    [Fact]
    public async Task An_instance_of_another_tenant_is_one_that_does_not_exist()
    {
        _instances.GetAsync("i1", Arg.Any<CancellationToken>()).Returns(Instance(status: InstanceStatus.Completed));
        _instances.GetAsync("i2", Arg.Any<CancellationToken>()).Returns(Instance("i2", tenant: "globex"));
        var info = await Plane.GetAsync(Ana, "i1", Ct);
        info!.Status.Should().Be("Completed");
        info.Result!.Value.GetProperty("ok").GetBoolean().Should().BeTrue();
        (await Plane.GetAsync(Ana, "i2", Ct)).Should().BeNull();
        (await Plane.GetAsync(Ana, "i3", Ct)).Should().BeNull();
        await FluentActions.Awaiting(async () => await Plane.ReadEventsAsync(Ana, "i2", 0, false, Ct).ToListAsync(Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.NotFound);
    }

    [Fact]
    public async Task Events_are_read_after_a_sequence_and_followed_until_the_instance_ends()
    {
        _instances.GetAsync("i1", Arg.Any<CancellationToken>()).Returns(Instance(), Instance(status: InstanceStatus.Completed));
        _events.ReadAsync("i1", 0, Arg.Any<CancellationToken>()).Returns(Stream(Event(1, "workflow.started"), Event(2, "executor.invoked", "{\"n\":1}")));
        _events.ReadAsync("i1", 2, Arg.Any<CancellationToken>()).Returns(Stream<EventEnvelope>(), Stream<EventEnvelope>());
        var read = await Plane.ReadEventsAsync(Ana, "i1", 0, follow: true, Ct).ToListAsync(Ct);
        read.Select(e => e.Sequence).Should().Equal(1L, 2L);
        read[1].Payload.GetProperty("n").GetInt32().Should().Be(1);
        read[0].Run.Should().Be(new RunId("run_1"));

        _events.ReadAsync("i1", 5, Arg.Any<CancellationToken>()).Returns(Stream<EventEnvelope>());
        (await Plane.ReadEventsAsync(Ana, "i1", 5, follow: false, Ct).ToListAsync(Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Pending_requests_are_the_open_approvals_and_the_unanswered_questions()
    {
        _instances.GetAsync("i1", Arg.Any<CancellationToken>()).Returns(Instance());
        _approvalStore.ListForInstanceAsync("i1", Arg.Any<CancellationToken>()).Returns([Approval("ap1"), Approval("ap2") with { State = ApprovalState.Approved }]);
        _events.ReadAsync("i1", 0, Arg.Any<CancellationToken>()).Returns(Stream(
            Event(1, WorkflowEventTypes.RequestPending, "{\"requestId\":\"r1\"}"),
            Event(2, WorkflowEventTypes.RequestPending, "{\"requestId\":\"r2\"}"),
            Event(3, WorkflowEventTypes.RequestAnswered, "{\"requestId\":\"r1\"}"),
            Event(4, WorkflowEventTypes.RequestPending, "[]"),
            Event(5, "workflow.waiting")));
        var pending = await Plane.GetRequestsAsync(Ana, "i1", Ct);
        pending.Select(p => (p.Id, p.Kind)).Should().Equal(("ap1", PendingKind.StepApproval), ("r2", PendingKind.Question));
        pending[0].Request.GetProperty("proposedInput").GetProperty("amount").GetInt32().Should().Be(5);
        pending[0].Assignees.Should().Equal("group:ops");
        pending[1].NodeId.Should().Be("n1");
    }

    [Fact]
    public async Task Control_results_become_studios_errors()
    {
        var response = JsonElement.Parse("{}");
        _control.RespondAsync("i1", "r1", response, Arg.Any<ClaimsPrincipal>(), "acme", Ct).Returns(ControlResult.Accepted(Instance()));
        await Plane.RespondAsync(Ana, "i1", "r1", response, Ct);

        foreach (var (kind, code) in new[]
                 {
                     (ControlResultKind.NotFound, StudioErrors.NotFound), (ControlResultKind.AlreadyAnswered, StudioErrors.InboxAlreadyDecided),
                     (ControlResultKind.UnknownWorkflow, "workflow.unknown"), (ControlResultKind.AlreadyTerminal, "workflow.already_terminal"),
                     (ControlResultKind.InvalidState, "workflow.invalid_state"),
                 })
        {
            _control.CancelAsync("i1", "stop", Arg.Any<ClaimsPrincipal>(), "acme", Ct).Returns(new ControlResult(kind));
            await FluentActions.Awaiting(async () => await Plane.CancelAsync(Ana, "i1", "stop", Ct))
                .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == code);
        }

        _control.SuspendAsync("i1", null, Arg.Any<ClaimsPrincipal>(), "acme", Ct).Returns(ControlResult.Accepted(Instance()));
        _control.ResumeSuspendedAsync("i1", null, Arg.Any<ClaimsPrincipal>(), "acme", Ct).Returns(ControlResult.Accepted(Instance()));
        await Plane.SuspendAsync(Ana, "i1", null, Ct);
        await Plane.ResumeAsync(Ana, "i1", null, Ct);
    }

    [Fact]
    public async Task A_rerun_starts_anew_or_from_the_last_checkpoint()
    {
        _control.RestartAsync("i1", null, "studio.rerun", Arg.Any<ClaimsPrincipal>(), "acme", Ct).Returns(ControlResult.Accepted(Instance("i9")));
        _control.ResumeAsync("i1", null, "studio.rerun", Arg.Any<ClaimsPrincipal>(), "acme", Ct).Returns(ControlResult.Accepted(Instance("i1")));
        (await Plane.RerunAsync(Ana, "i1", fromLastCheckpoint: false, Ct)).Should().Be(new FlowRunStarted("i9", false));
        (await Plane.RerunAsync(Ana, "i1", fromLastCheckpoint: true, Ct)).Should().Be(new FlowRunStarted("i1", false));
    }

    [Fact]
    public async Task Approvals_are_listed_for_the_workspace_or_for_one_run()
    {
        _approvalStore.QueryPendingAsync("acme", null, 100, Arg.Any<CancellationToken>()).Returns([Approval("ap1"), Approval("ap2", tenant: "globex")]);
        _instances.GetAsync("i1", Arg.Any<CancellationToken>()).Returns(Instance());
        var listed = await Plane.ListApprovalsAsync(Ana, new ApprovalQuery(), Ct);
        listed.Should().ContainSingle().Which.Should().Match<PendingItem>(p => p.Id == "ap1" && p.Run == new RunId("run_1") && p.OnExpiry == "DeadStop");

        _instances.FindByIdempotencyKeyAsync("acme", "run_1", Arg.Any<CancellationToken>()).Returns(Instance());
        _approvalStore.ListForInstanceAsync("i1", Arg.Any<CancellationToken>()).Returns([Approval("ap1")]);
        (await Plane.ListApprovalsAsync(Ana, new ApprovalQuery { Run = new RunId("run_1") }, Ct)).Select(p => p.Id).Should().Equal("ap1");
        (await Plane.ListApprovalsAsync(Ana, new ApprovalQuery { Run = new RunId("run_9") }, Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task A_decision_is_applied_as_the_caller_and_its_refusals_are_named()
    {
        _approvals.ApplyDecisionAsync("ap1", Arg.Any<ApprovalDecisionInput>(), Arg.Any<ClaimsPrincipal>(), "acme", Ct).Returns(new DecisionResult(DecisionResultKind.Accepted));
        await Plane.DecideAsync(Ana, "ap1", new StudioApprovalDecision(ApprovalVerdict.ApproveWithModification, "user:ana") { Modified = JsonElement.Parse("{}"), Reason = "r" }, Ct);
        await _approvals.Received().ApplyDecisionAsync("ap1", Arg.Is<ApprovalDecisionInput>(i => i.Decision == ApprovalOutcomeKind.ApproveWithModification && i.Comment == "r"),
            Arg.Is<ClaimsPrincipal>(c => c.HasClaim("permission", "prism.workflow.approve")), "acme", Ct);

        foreach (var (who, kind, code) in new[]
                 {
                     (Ana, DecisionResultKind.NotFound, StudioErrors.NotFound), (Ana, DecisionResultKind.AlreadyDecided, StudioErrors.InboxAlreadyDecided),
                     (Ana, DecisionResultKind.Forbidden, StudioErrors.InboxNotAssigned), (Viewer, DecisionResultKind.Forbidden, StudioErrors.AuthComponentRefused),
                     (Ana, DecisionResultKind.InvalidModification, PlaneErrors.InvalidRequest),
                 })
        {
            _approvals.ApplyDecisionAsync("ap2", Arg.Any<ApprovalDecisionInput>(), Arg.Any<ClaimsPrincipal>(), "acme", Ct).Returns(new DecisionResult(kind));
            await FluentActions.Awaiting(async () => await Plane.DecideAsync(who, "ap2", new StudioApprovalDecision(ApprovalVerdict.Reject, who.Subject), Ct))
                .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == code);
        }
    }

    [Fact]
    public async Task A_domain_event_is_published_for_the_workspace()
    {
        await Plane.PublishEventAsync(Ana, "order.paid", "o1", JsonElement.Parse("{\"id\":1}"), Ct);
        await _publisher.Received().PublishAsync(Arg.Is<DomainEventMessage>(m => m.Topic == "order.paid" && m.CorrelationKey == "o1" && m.TenantId == "acme"
            && m.PayloadJson == "{\"id\":1}" && m.OccurredAt == DateTimeOffset.UnixEpoch), Ct);
    }

    [Fact]
    public async Task Erasure_needs_its_permission_and_reports_what_was_removed()
    {
        await FluentActions.Awaiting(async () => await Plane.EraseInstanceAsync(Viewer, "i1", Ct)).Should().ThrowAsync<PlaneException>()
            .Where(e => e.Error.Code == StudioErrors.AuthComponentRefused);
        await FluentActions.Awaiting(async () => await Plane.EraseTenantAsync(Viewer, Ct)).Should().ThrowAsync<PlaneException>()
            .Where(e => e.Error.Code == StudioErrors.AuthComponentRefused);

        _eraser.EraseInstanceAsync("i1", "acme", "user:ana", Ct).Returns(new ErasureResult(ErasureResultKind.Erased, new Dictionary<string, int> { ["events"] = 4 }));
        _eraser.EraseTenantAsync("acme", "user:ana", Ct).Returns(new ErasureResult(ErasureResultKind.Erased, new Dictionary<string, int> { ["instances"] = 2 }));
        (await Plane.EraseInstanceAsync(Ana, "i1", Ct)).Removed.Should().Contain("events", 4);
        (await Plane.EraseTenantAsync(Ana, Ct)).Removed.Should().Contain("instances", 2);

        foreach (var (kind, code) in new[]
                 {
                     (ErasureResultKind.NotFound, StudioErrors.NotFound), (ErasureResultKind.Running, "workflow.running"), (ErasureResultKind.Unsupported, StudioErrors.PlaneUnsupported),
                 })
        {
            _eraser.EraseInstanceAsync("i2", "acme", "user:ana", Ct).Returns(new ErasureResult(kind, new Dictionary<string, int>()));
            await FluentActions.Awaiting(async () => await Plane.EraseInstanceAsync(Ana, "i2", Ct)).Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == code);
        }
    }
}
