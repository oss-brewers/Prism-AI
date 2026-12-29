using System.Net;
using System.Text.Json;
using static Prism.Studio.Planes.Http.Tests.Rig;

namespace Prism.Studio.Planes.Http.Tests;

/// <summary>T12.3: the run plane over Prism AI Workflow's API.</summary>
public sealed class HttpRunPlaneTests
{
    private const string Instance = """{"instanceId":"i1","workflowName":"flow","workflowVersion":"2","status":"AwaitingApproval","createdAt":"2026-12-28T10:00:00Z","terminalReason":null}""";

    private static (HttpRunPlane Plane, RecordedComponent Component) Make(Func<Received, HttpResponseMessage> answer)
    {
        var component = new RecordedComponent(answer);
        return (new HttpRunPlane(Transport(Components.Workflow, component)), component);
    }

    [Fact]
    public async Task An_instance_is_started_with_the_run_as_its_idempotency_key()
    {
        var (plane, component) = Make(_ => RecordedComponent.Json(Instance, HttpStatusCode.Accepted));
        var started = await plane.StartAsync(Ana, new FlowRunStart("flow", "2", new RunId("run-1"))
        {
            Context = JsonElement.Parse("""{"q":"x"}"""),
            CorrelationId = "s1",
            MaxLifetime = TimeSpan.FromHours(1),
            Interactive = true,
        }, Ct);
        started.Should().Be(new FlowRunStarted("i1", false));
        component.Last.PathAndQuery.Should().Be("/workflows/flow/instances?version=2");
        component.Last.Headers[PlaneTransport.IdempotencyHeader].Should().Be("run-1");
        component.Last.Body.Should().Be("""{"context":{"q":"x"},"correlationId":"s1","maxLifetime":"01:00:00","claimImmediately":true}""");
    }

    [Fact]
    public async Task An_unknown_workflow_is_not_found()
    {
        var (plane, _) = Make(_ => RecordedComponent.Json("""{"title":"Unknown workflow","status":404}""", HttpStatusCode.NotFound));
        var failure = await FluentActions.Awaiting(async () => await plane.StartAsync(Ana, new FlowRunStart("x", "1", new RunId("r")), Ct)).Should().ThrowAsync<PlaneException>();
        failure.Which.Error.Kind.Should().Be(ErrorKind.NotFound);
    }

    [Fact]
    public async Task An_instance_is_read_and_an_unknown_one_is_null()
    {
        var (plane, _) = Make(r => r.PathAndQuery == "/instances/i1" ? RecordedComponent.Json(Instance) : RecordedComponent.Status(HttpStatusCode.NotFound));
        var info = await plane.GetAsync(Ana, "i1", Ct);
        info!.Should().BeEquivalentTo(new FlowRunInfo("i1", "flow", "2", "AwaitingApproval") { CreatedAt = DateTimeOffset.Parse("2026-12-28T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture) });
        (await plane.GetAsync(Ana, "i9", Ct)).Should().BeNull();
    }

    [Fact]
    public async Task History_is_read_a_page_at_a_time_from_after_the_sequence()
    {
        var page1 = string.Join(',', Enumerable.Range(4, 1000).Select(i => $$"""{"sequence":{{i}},"eventType":"executor.invoked","payloadJson":"{\"n\":{{i}}}","occurredAt":"2026-12-28T10:00:00Z","isStreamOnly":false}"""));
        var (plane, component) = Make(r => r.PathAndQuery switch
        {
            "/instances/i1" => RecordedComponent.Json(Instance),
            "/instances/i1/events/history?from=4&limit=1000" => RecordedComponent.Json($$"""{"items":[{{page1}}],"total":1001}"""),
            "/instances/i1/events/history?from=1004&limit=1000" => RecordedComponent.Json("""{"items":[{"sequence":1004,"eventType":"workflow.completed","payloadJson":"{}","isStreamOnly":true}]}"""),
            _ => RecordedComponent.Status(HttpStatusCode.NotFound),
        });
        var events = await plane.ReadEventsAsync(Ana, "i1", 3, follow: false, Ct).ToListAsync(Ct);
        events.Should().HaveCount(1001);
        events[0].Sequence.Should().Be(4);
        events[0].Payload.GetProperty("n").GetInt32().Should().Be(4);
        events[^1].Sequence.Should().BeNull("a stream-only event has no place in the sequence");
        events[0].Run.Should().Be(new RunId("i1"));
        component.Requests.Should().HaveCount(3);
        await FluentActions.Awaiting(async () => await plane.ReadEventsAsync(Ana, "i9", 0, false, Ct).ToListAsync(Ct)).Should().ThrowAsync<PlaneException>()
            .Where(e => e.Error.Code == StudioErrors.NotFound);
    }

    [Fact]
    public async Task Events_are_followed_from_the_last_event_seen()
    {
        var (plane, component) = Make(_ => RecordedComponent.Sse("event: executor.invoked\nid: 5\ndata: {\"a\":1}\n\nevent: llm.delta\ndata: {\"t\":\"x\"}\n\nevent: workflow.terminated\nid: 6\ndata: {}\n\n"));
        var events = await plane.ReadEventsAsync(Ana, "i1", 4, follow: true, Ct).ToListAsync(Ct);
        events.Select(e => (e.Sequence, e.Type)).Should().Equal((5L, "executor.invoked"), (null, "llm.delta"), (6L, "workflow.terminated"));
        component.Last.Headers["Last-Event-ID"].Should().Be("4");
    }

    [Fact]
    public async Task Requests_and_approvals_are_read_and_answered()
    {
        var (plane, component) = Make(r => (r.Method.Method, r.PathAndQuery) switch
        {
            ("GET", "/instances/i1/requests") => RecordedComponent.Json("""{"items":[{"requestId":"q1","portId":"ask","state":"Pending","request":{"nodeId":"n1","question":"Why?"},"createdAt":"2026-12-28T10:00:00Z"},{"requestId":"q0","state":"Answered"}]}"""),
            ("GET", "/approvals?limit=100") => RecordedComponent.Json("""{"items":[{"approvalId":"a1","instanceId":"i1","executorId":"n2","reason":"Check","state":"Pending","assignees":["group:approvers"],"requiredApprovers":2,"allowModification":true,"createdAt":"2026-12-28T10:00:00Z"}]}"""),
            ("GET", "/instances/i1/approvals") => RecordedComponent.Json("""{"items":[{"approvalId":"a1","instanceId":"i1","state":"Approved"}]}"""),
            _ => RecordedComponent.Status(HttpStatusCode.Accepted),
        });
        var question = (await plane.GetRequestsAsync(Ana, "i1", Ct)).Single();
        question.Id.Should().Be("q1");
        question.NodeId.Should().Be("n1");
        question.Kind.Should().Be(PendingKind.Question);
        await plane.RespondAsync(Ana, "i1", "q1", JsonElement.Parse("\"because\""), Ct);
        component.Last.PathAndQuery.Should().Be("/instances/i1/requests/q1/response");
        component.Last.Body.Should().Be("""{"response":"because"}""");

        var approval = (await plane.ListApprovalsAsync(Ana, new ApprovalQuery(), Ct)).Single();
        approval.Kind.Should().Be(PendingKind.StepApproval);
        approval.NodeId.Should().Be("n2");
        approval.RequiredApprovers.Should().Be(2);
        approval.Request.GetProperty("allowModification").GetBoolean().Should().BeTrue();
        (await plane.ListApprovalsAsync(Ana, new ApprovalQuery { Assignees = ["user:other"] }, Ct)).Should().BeEmpty();
        (await plane.ListApprovalsAsync(Ana, new ApprovalQuery { Run = new RunId("i1") }, Ct)).Should().BeEmpty("a decided approval waits for no one");

        await plane.DecideAsync(Ana, "a1", new ApprovalDecision(ApprovalVerdict.ApproveWithModification, "user:ana") { Reason = "ok", Modified = JsonElement.Parse("""{"x":1}""") }, Ct);
        component.Last.PathAndQuery.Should().Be("/approvals/a1/decision");
        component.Last.Body.Should().Be("""{"decision":"approve_with_modification","comment":"ok","modifiedInput":{"x":1}}""");
        await plane.DecideAsync(Ana, "a1", new ApprovalDecision(ApprovalVerdict.Reject, "user:ana"), Ct);
        component.Last.Body.Should().Contain("\"decision\":\"reject\"");
    }

    [Fact]
    public async Task An_unknown_instances_requests_are_not_found()
    {
        var (plane, _) = Make(_ => RecordedComponent.Status(HttpStatusCode.NotFound));
        await FluentActions.Awaiting(async () => await plane.GetRequestsAsync(Ana, "i9", Ct)).Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.NotFound);
    }

    [Fact]
    public async Task Control_rerun_and_events_go_to_their_routes()
    {
        var (plane, component) = Make(r => r.PathAndQuery.EndsWith("/rerun", StringComparison.Ordinal)
            ? RecordedComponent.Json("""{"instanceId":"i2"}""", HttpStatusCode.Accepted)
            : r.PathAndQuery.EndsWith("/resume", StringComparison.Ordinal)
                ? RecordedComponent.Json("""{"title":"Invalid state for this action"}""", HttpStatusCode.Conflict)
                : RecordedComponent.Json(Instance, HttpStatusCode.Accepted));
        await plane.CancelAsync(Ana, "i1", "stop", Ct);
        component.Last.PathAndQuery.Should().Be("/instances/i1/cancel");
        component.Last.Body.Should().Be("""{"reason":"stop"}""");
        await plane.SuspendAsync(Ana, "i1", null, Ct);
        component.Last.PathAndQuery.Should().Be("/instances/i1/suspend");
        (await FluentActions.Awaiting(async () => await plane.ResumeAsync(Ana, "i1", null, Ct)).Should().ThrowAsync<PlaneException>())
            .Which.Error.Code.Should().Be("workflow.invalid_state_for_this_action");
        (await plane.RerunAsync(Ana, "i1", fromLastCheckpoint: true, Ct)).InstanceId.Should().Be("i2");
        component.Last.Body.Should().Contain("\"mode\":\"resume\"");
        await plane.PublishEventAsync(Ana, "orders.placed", "k1", JsonElement.Parse("""{"id":1}"""), Ct);
        component.Last.PathAndQuery.Should().Be("/events");
        component.Last.Body.Should().Be("""{"topic":"orders.placed","payload":{"id":1},"correlationKey":"k1"}""");
    }

    [Fact]
    public async Task Erasure_is_checked_against_the_role_map_first_and_reports_what_was_removed()
    {
        var (plane, component) = Make(_ => RecordedComponent.Json("""{"removed":{"instances":2,"events":10},"total":12}"""));
        (await plane.EraseInstanceAsync(Ana, "i1", Ct)).Removed["events"].Should().Be(10);
        component.Last.PathAndQuery.Should().Be("/instances/i1");
        (await plane.EraseTenantAsync(Ana, Ct)).Removed["instances"].Should().Be(2);
        component.Last.PathAndQuery.Should().Be("/tenants/acme");
        var refused = await FluentActions.Awaiting(async () => await plane.EraseTenantAsync(Viewer, Ct)).Should().ThrowAsync<PlaneException>();
        refused.Which.Error.Code.Should().Be(StudioErrors.AuthComponentRefused);
        refused.Which.Error.Details["permission"].Should().Be("prism.workflow.erase-tenant");
        component.Requests.Should().HaveCount(2);
    }

    [Fact]
    public async Task The_plane_names_its_component()
    {
        var (plane, _) = Make(_ => RecordedComponent.Json("{}"));
        plane.Component.Should().Be(Components.Workflow);
        plane.IsAvailable.Should().BeTrue();
        (await plane.CheckAsync(Ct)).Reachable.Should().BeTrue();
    }
}
