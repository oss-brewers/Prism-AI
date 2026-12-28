using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.AI;
using Prism.Studio.Infrastructure.Audit;
using static Prism.Studio.Planes.Http.Tests.Rig;

namespace Prism.Studio.Planes.Http.Tests;

/// <summary>T12.3: the agent plane over Prism-Agents' server routes, and what a binding over HTTP cannot do (L06, section 9).</summary>
public sealed class HttpAgentPlaneTests
{
    private const string Settings = """
        {"tenant":"acme","version":2,"settings":{
          "limitCeiling":{"maxSteps":10,"maxTokens":1000,"maxActiveTime":"00:05:00","maxToolCallsPerStep":4},
          "tools":{"allowed":["search"],"maxRisk":"stateChanging","hostedTools":["codeInterpreter"],"mcpServers":[{"name":"files","url":"https://mcp.example/","headers":{"X-Key":"files-key"},"defaultRisk":"readOnly","allowedTools":null,"pinnedToolsHash":"sha256:ab"}],"httpFetchHosts":null},
          "captureContent":true,
          "sandbox":{"minimumIsolation":"virtualMachine","limits":{"processors":1.5,"memoryBytes":1024,"wallClock":"00:00:30","outputBytes":2048},"networkDestinations":[{"host":"pypi.org","port":443}]},
          "retention":{"runs":"30.00:00:00","sessions":null},
          "approvals":{"rules":[{"subject":"tool:delete","mode":"requireApproval","assignees":["group:approvers"],"requiredApprovers":2,"expiresAfter":"01:00:00"}]},
          "prismRag":{"endpoint":"https://rag.example/","workspace":"acme","credential":"rag-key","allowServiceIdentity":true,"datasets":["d1"],"timeout":"00:00:20"},
          "allowUriInput":true,
          "lifecycleDeliveries":{"kept":true}}}
        """;

    private const string Pending = """
        {"items":[{"requestId":"r1/2/c3","kind":"approval","step":2,"run":"r1","callId":"c3","tool":"delete","approval":{"subject":"tool:delete","rule":"rule-1","reason":"risky","approvers":{"assignees":["group:approvers"],"requiredApprovers":2},"expiresAt":"2026-12-28T11:00:00Z"}}]}
        """;

    private static (HttpAgentPlane Plane, RecordedComponent Component) Make(Func<Received, HttpResponseMessage> answer, IStudioAuditor? outbox = null)
    {
        var component = new RecordedComponent(answer);
        return (new HttpAgentPlane(Transport(Components.Agents, component, Options("agents-api")), outbox), component);
    }

    [Fact]
    public async Task Settings_are_projected_and_written_back_over_the_current_document()
    {
        var (plane, component) = Make(r => r.Method == HttpMethod.Get ? RecordedComponent.Json(Settings) : RecordedComponent.Json("""{"tenant":"acme","version":3}"""));
        var read = await plane.GetTenantSettingsAsync(Ana, Ct);
        read.Version.Should().Be(2);
        var s = read.Value;
        s.LimitCeiling!.MaxSteps.Should().Be(10);
        s.LimitCeiling.MaxActiveTime.Should().Be(TimeSpan.FromMinutes(5));
        s.Tools.MaxRisk.Should().Be("StateChanging");
        s.Tools.HostedTools.Should().Equal("CodeInterpreter");
        s.Tools.McpServers.Single().DefaultRisk.Should().Be("ReadOnly");
        s.Tools.McpServers.Single().Headers["X-Key"].Should().Be("files-key");
        s.Sandbox.MinimumIsolation.Should().Be("VirtualMachine");
        s.Sandbox.Processors.Should().Be(1.5);
        s.Sandbox.NetworkDestinations.Should().Equal("pypi.org:443");
        s.Retention.Runs.Should().Be(TimeSpan.FromDays(30));
        s.Approvals.Rules.Single().Mode.Should().Be("RequireApproval");
        s.Approvals.Rules.Single().RequiredApprovers.Should().Be(2);
        s.PrismRag.Datasets.Should().Equal("d1");
        s.PrismRag.Timeout.Should().Be(TimeSpan.FromSeconds(20));
        s.AllowUriInput.Should().BeTrue();

        var written = await plane.UpdateTenantSettingsAsync(Ana, s with { CaptureContent = false, Sandbox = s.Sandbox with { Processors = null, MemoryBytes = null, WallClock = null, OutputBytes = null } }, 2, Ct);
        written.Version.Should().Be(3);
        var body = JsonNode.Parse(component.Last.Body!)!;
        body["version"]!.GetValue<int>().Should().Be(2);
        body["settings"]!["lifecycleDeliveries"]!["kept"]!.GetValue<bool>().Should().BeTrue("a field Studio does not project is kept");
        body["settings"]!["limitCeiling"]!["maxToolCallsPerStep"]!.GetValue<int>().Should().Be(4);
        body["settings"]!["captureContent"]!.GetValue<bool>().Should().BeFalse();
        body["settings"]!["tools"]!["maxRisk"]!.GetValue<string>().Should().Be("stateChanging");
        body["settings"]!["sandbox"]!["limits"].Should().BeNull();
        body["settings"]!["sandbox"]!["networkDestinations"]![0]!["port"]!.GetValue<int>().Should().Be(443);
        body["settings"]!["approvals"]!["rules"]![0]!["mode"]!.GetValue<string>().Should().Be("requireApproval");
    }

    [Fact]
    public async Task A_settings_document_without_a_ceiling_or_limits_round_trips()
    {
        var (plane, component) = Make(r => r.Method == HttpMethod.Get ? RecordedComponent.Json("""{"version":0,"settings":{}}""") : RecordedComponent.Json("""{"version":1}"""));
        var read = await plane.GetTenantSettingsAsync(Ana, Ct);
        read.Value.LimitCeiling.Should().BeNull();
        read.Value.Tools.MaxRisk.Should().Be("Destructive");
        await plane.UpdateTenantSettingsAsync(Ana, read.Value with { LimitCeiling = new Canvas.LimitSettings { MaxSteps = 3 }, Sandbox = new AgentSandboxPolicy { WallClock = TimeSpan.FromSeconds(9) } }, 0, Ct);
        var body = JsonNode.Parse(component.Last.Body!)!;
        body["settings"]!["limitCeiling"]!["maxSteps"]!.GetValue<int>().Should().Be(3);
        body["settings"]!["sandbox"]!["limits"]!["wallClock"]!.GetValue<string>().Should().Be("00:00:09");
    }

    [Fact]
    public async Task The_approval_policy_and_the_tenant_are_written()
    {
        var (plane, component) = Make(_ => RecordedComponent.Json("{}"));
        await plane.UpdateApprovalPolicyAsync(Ana, new AgentApprovalPolicy { Rules = [new AgentApprovalRule("tool:x") { Mode = "Autonomous" }] }, Ct);
        component.Last.PathAndQuery.Should().Be("/agents-api/tenant/approval-policy");
        component.Last.Body.Should().Contain("\"mode\":\"autonomous\"");
        await plane.EnsureTenantAsync(Ana, Ct);
        component.Last.PathAndQuery.Should().Be("/agents-api/admin/tenants/acme");
        component.Last.Headers[PlaneTransport.IdempotencyHeader].Should().Be("tenant:acme");
        await plane.SuspendTenantAsync(Ana, "unpaid", Ct);
        component.Last.Body.Should().Be("""{"reason":"unpaid"}""");
        await plane.ResumeTenantAsync(Ana, Ct);
        component.Last.PathAndQuery.Should().Be("/agents-api/admin/tenants/acme/resume");
    }

    [Fact]
    public async Task A_run_is_started_with_Studios_run_as_its_idempotency_key()
    {
        var (plane, component) = Make(_ => RecordedComponent.Json("""{"run":"agents-run-1","session":"s1"}""", HttpStatusCode.Accepted));
        var run = new RunId("studio-run-1");
        var started = await plane.StartRunAsync(Ana, new AgentRunStart("helper", "3", run)
        {
            Input = [new ChatMessage(ChatRole.System, "ignored"), new ChatMessage(ChatRole.User, "Hello"), new ChatMessage(ChatRole.Assistant, "Hi")],
            Metadata = new Dictionary<string, string> { ["prism.studio.app"] = "a1" },
            DryRun = true,
        }, Ct);
        started.Should().Be(new AgentRunStarted(new RunId("agents-run-1"), "s1"));
        component.Last.PathAndQuery.Should().Be("/agents-api/agents/helper/runs");
        component.Last.Headers[PlaneTransport.IdempotencyHeader].Should().Be("studio-run-1");
        var body = JsonElement.Parse(component.Last.Body!);
        body.GetProperty("input").GetArrayLength().Should().Be(2);
        body.GetProperty("input")[1].GetProperty("role").GetString().Should().Be("assistant");
        body.GetProperty("agentVersion").GetString().Should().Be("3");
        body.GetProperty("dryRun").GetBoolean().Should().BeTrue();
        body.GetProperty("metadata").GetProperty("prism.studio.run").GetString().Should().Be("studio-run-1");
    }

    [Fact]
    public async Task A_waiting_run_is_read_with_what_it_waits_for()
    {
        var (plane, _) = Make(r => r.PathAndQuery switch
        {
            "/agents-api/runs/r1" => RecordedComponent.Json("""{"id":"r1","agentName":"helper","status":"waitingForApproval","statusAt":"2026-12-28T10:00:00Z","projectedSequence":7,"cost":0.25}"""),
            "/agents-api/runs/r1/pending" => RecordedComponent.Json(Pending),
            _ => RecordedComponent.Status(HttpStatusCode.NotFound),
        });
        var info = await plane.GetRunAsync(Ana, new RunId("r1"), Ct);
        info!.Status.Should().Be("WaitingForApproval");
        info.LastSequence.Should().Be(7);
        info.Cost.Should().Be(0.25m);
        var pending = info.Pending.Single();
        pending.Id.Should().Be("r1/2/c3");
        pending.Kind.Should().Be(PendingKind.ToolApproval);
        pending.Assignees.Should().Equal("group:approvers");
        pending.RequiredApprovers.Should().Be(2);
        pending.Policy.Should().Be("rule-1");
        pending.Request.GetProperty("tool").GetString().Should().Be("delete");
        (await plane.GetPendingAsync(Ana, new RunId("r1"), Ct)).Should().ContainSingle();
        (await plane.GetRunAsync(Ana, new RunId("r2"), Ct)).Should().BeNull();
        await FluentActions.Awaiting(async () => await plane.GetPendingAsync(Ana, new RunId("r2"), Ct)).Should().ThrowAsync<PlaneException>()
            .Where(e => e.Error.Code == StudioErrors.NotFound);
    }

    [Fact]
    public async Task A_run_record_is_read_with_its_tool_calls_and_passages()
    {
        var (plane, _) = Make(r => r.PathAndQuery switch
        {
            "/agents-api/runs/r1" => RecordedComponent.Json("""{"id":"r1","agentName":"helper","agentVersion":"3","parentRun":"r0","status":"failed","error":{"code":"tool.failed","message":"boom","retryable":true},"inputTokens":5,"outputTokens":6,"createdAt":"2026-12-28T10:00:00Z","finishedAt":"2026-12-28T10:01:00Z","dryRun":true}"""),
            "/agents-api/runs/r1/result" => RecordedComponent.Json("""
                {"messages":[{"role":"assistant","contents":[{"$type":"functionCall","callId":"c1","name":"search","arguments":{"q":"x"}}]},
                             {"role":"tool","contents":[{"$type":"functionResult","callId":"c1","result":"found"}]},
                             {"role":"assistant","contents":[{"$type":"functionCall","callId":"c2","name":"open","arguments":{}}]}],
                 "sources":[{"number":1,"document":"doc-1","documentName":"A","pages":[2,3],"score":0.9,"step":1,"dataset":"d1"}]}
                """),
            _ => RecordedComponent.Status(HttpStatusCode.NotFound),
        });
        var record = await plane.GetRunRecordAsync(Ana, new RunId("r1"), Ct);
        record!.Status.Should().Be("Failed");
        record.ParentRun.Should().Be(new RunId("r0"));
        record.Error!.Code.Should().Be("tool.failed");
        record.ToolCalls.Select(c => (c.Step, c.Tool, c.State)).Should().Equal((1, "search", "Completed"), (2, "open", "Started"));
        record.ToolCalls[0].Result!.Value.GetString().Should().Be("found");
        record.Sources.Single().Pages.Should().Equal(2, 3);
        record.StartedAt.Should().Be(DateTimeOffset.Parse("2026-12-28T10:00:00Z", System.Globalization.CultureInfo.InvariantCulture));
        (await plane.GetRunRecordAsync(Ana, new RunId("r9"), Ct)).Should().BeNull();
    }

    [Fact]
    public async Task Events_that_do_not_follow_end_at_the_runs_last_event()
    {
        HttpAgentPlane.CaughtUpWait = TimeSpan.FromMilliseconds(50);
        var (plane, component) = Make(r => r.PathAndQuery switch
        {
            "/agents-api/runs/r1" => RecordedComponent.Json("""{"status":"running","projectedSequence":2}"""),
            "/agents-api/runs/r1/events?after=0" => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new EndlessStream("id: 1\nevent: run.started\ndata: {\"type\":\"run.started\",\"run\":\"r1\",\"at\":\"2026-12-28T10:00:00Z\"}\n\nevent: content.delta\ndata: {\"type\":\"content.delta\"}\n\nid: 2\nevent: step.started\ndata: {\"type\":\"step.started\"}\n\n")) },
            _ => RecordedComponent.Status(HttpStatusCode.NotFound),
        });
        var events = await plane.ReadEventsAsync(Ana, new RunId("r1"), 0, follow: false, includeTree: false, Ct).ToListAsync(Ct);
        events.Select(e => (e.Sequence, e.Type)).Should().Equal((1L, "run.started"), (null, "content.delta"), (2L, "step.started"));
        events[0].Run.Should().Be(new RunId("r1"));
        component.Requests.Last().Headers["Accept"].Should().Contain("text/event-stream");
    }

    [Fact]
    public async Task Events_of_a_run_already_read_to_its_end_are_none_and_an_unknown_run_is_not_found()
    {
        var (plane, _) = Make(r => r.PathAndQuery switch
        {
            "/agents-api/runs/r1" => RecordedComponent.Json("""{"status":"waitingForInput","projectedSequence":4}"""),
            "/agents-api/runs/r1/pending" => RecordedComponent.Json("""{"items":[]}"""),
            _ => RecordedComponent.Status(HttpStatusCode.NotFound),
        });
        (await plane.ReadEventsAsync(Ana, new RunId("r1"), 4, follow: false, includeTree: false, Ct).ToListAsync(Ct)).Should().BeEmpty();
        await FluentActions.Awaiting(async () => await plane.ReadEventsAsync(Ana, new RunId("r2"), 0, false, false, Ct).ToListAsync(Ct)).Should().ThrowAsync<PlaneException>()
            .Where(e => e.Error.Code == StudioErrors.NotFound);
    }

    [Fact]
    public async Task An_error_in_a_stream_is_the_components_error()
    {
        var (plane, _) = Make(r => r.PathAndQuery == "/agents-api/runs/r1" ? RecordedComponent.Json("""{"status":"completed","projectedSequence":1}""")
            : RecordedComponent.Sse("event: error\ndata: {\"code\":\"run.stream_failed\",\"retryable\":true,\"detail\":\"lost\"}\n\n"));
        await FluentActions.Awaiting(async () => await plane.ReadEventsAsync(Ana, new RunId("r1"), 0, true, false, Ct).ToListAsync(Ct)).Should().ThrowAsync<PlaneException>()
            .Where(e => e.Error.Code == "run.stream_failed" && e.Error.Retryable);
    }

    [Fact]
    public async Task Decisions_answers_and_control_go_to_their_routes()
    {
        var (plane, component) = Make(_ => RecordedComponent.Status(HttpStatusCode.NoContent));
        var run = new RunId("r1");
        await plane.DecideAsync(Ana, run, "r1/2/c3", new ApprovalDecision(ApprovalVerdict.Reject, "user:ana") { Reason = "no" }, Ct);
        component.Last.PathAndQuery.Should().Be("/agents-api/runs/r1/approvals/r1%2F2%2Fc3");
        component.Last.Body.Should().Be("""{"decision":"reject","reason":"no"}""");
        await plane.DecideAsync(Ana, run, "q", new ApprovalDecision(ApprovalVerdict.ApproveWithModification, "user:ana") { Modified = JsonElement.Parse("""{"name":"a"}""") }, Ct);
        component.Last.Body.Should().Contain("\"decision\":\"approve\"").And.Contain("\"arguments\":{\"name\":\"a\"}");
        await FluentActions.Awaiting(async () => await plane.DecideAsync(Ana, run, "q", new ApprovalDecision(ApprovalVerdict.ApproveWithModification, "user:ana"), Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Kind == ErrorKind.Validation);
        await plane.AnswerAsync(Ana, run, "q1", JsonElement.Parse("42"), Ct);
        component.Last.PathAndQuery.Should().Be("/agents-api/runs/r1/inputs/q1");
        component.Last.Body.Should().Be("""{"answer":42}""");
        await plane.CancelAsync(Ana, run, "stop", Ct);
        component.Last.PathAndQuery.Should().Be("/agents-api/runs/r1/cancel");
        await plane.SuspendAsync(Ana, run, null, Ct);
        component.Last.PathAndQuery.Should().Be("/agents-api/runs/r1/suspend");
        await plane.ResumeAsync(Ana, run, null, Ct);
        component.Last.PathAndQuery.Should().Be("/agents-api/runs/r1/resume");
    }

    [Fact]
    public async Task Approvals_are_listed_from_the_queue_and_filtered()
    {
        var (plane, _) = Make(_ => RecordedComponent.Json("""
            {"items":[{"requestId":"r1/1/c1","run":"r1","step":1,"callId":"c1","tool":"delete","subject":"tool:delete","rule":"rule-1","assignees":["group:approvers"],"requiredApprovers":1,"raisedAt":"2026-12-28T10:00:00Z","separateFromRequester":true,"requestedFor":"user:bob"},
                      {"requestId":"r2/1/c1","run":"r2","assignees":["group:others"],"raisedAt":"2026-12-28T09:00:00Z"}]}
            """));
        var all = await plane.ListApprovalsAsync(Ana, new ApprovalQuery(), Ct);
        all.Select(p => p.Id).Should().Equal("r2/1/c1", "r1/1/c1");
        all[1].SeparateFrom.Should().Be("user:bob");
        (await plane.ListApprovalsAsync(Ana, new ApprovalQuery { Assignees = ["group:approvers"] }, Ct)).Select(p => p.Id).Should().Equal("r1/1/c1");
    }

    [Fact]
    public async Task Without_an_approval_queue_the_waiting_runs_are_read()
    {
        var (plane, _) = Make(r => r.PathAndQuery switch
        {
            "/agents-api/approvals?limit=100" => RecordedComponent.Json("""{"code":"host.not_supported"}""", HttpStatusCode.NotImplemented),
            "/agents-api/runs?status=waitingForApproval&limit=100" => RecordedComponent.Json("""{"items":[{"id":"r1","statusAt":"2026-12-28T10:00:00Z"}]}"""),
            "/agents-api/runs?status=waitingForInput&limit=100" => RecordedComponent.Json("""{"items":[]}"""),
            "/agents-api/runs/r1/pending" => RecordedComponent.Json(Pending),
            "/agents-api/runs/r1" => RecordedComponent.Json("""{"status":"waitingForApproval"}"""),
            _ => RecordedComponent.Status(HttpStatusCode.NotFound),
        });
        (await plane.ListApprovalsAsync(Ana, new ApprovalQuery(), Ct)).Single().Id.Should().Be("r1/2/c3");
        (await plane.ListApprovalsAsync(Ana, new ApprovalQuery { Run = new RunId("r1") }, Ct)).Single().Id.Should().Be("r1/2/c3");
    }

    [Fact]
    public async Task Deletions_answer_the_components_operation()
    {
        var (plane, component) = Make(r => r.PathAndQuery.Contains("/operations/", StringComparison.Ordinal)
            ? r.PathAndQuery.EndsWith("op-1", StringComparison.Ordinal) ? RecordedComponent.Json("""{"id":"op-1","state":"completed"}""") : RecordedComponent.Status(HttpStatusCode.NotFound)
            : RecordedComponent.Json("""{"operation":"op-1"}""", HttpStatusCode.Accepted));
        (await plane.DeleteSessionAsync(Ana, "s1", Ct)).Should().Be(new OperationRef(Components.Agents, "op-1"));
        component.Last.PathAndQuery.Should().Be("/agents-api/sessions/s1");
        await plane.DeleteUserDataAsync(Ana, "user:bob", Ct);
        component.Last.PathAndQuery.Should().Be("/agents-api/users/user%3Abob/data");
        await plane.DeleteTenantAsync(Ana, Ct);
        component.Last.PathAndQuery.Should().Be("/agents-api/admin/tenants/acme/deletion");
        (await plane.GetOperationAsync(Ana, "op-1", Ct))!.State.Should().Be("Completed");
        (await plane.GetOperationAsync(Ana, "op-2", Ct)).Should().BeNull();
    }

    [Fact]
    public async Task An_audit_record_goes_to_the_outbox_and_the_chain_is_not_read_over_HTTP()
    {
        var outbox = Substitute.For<IStudioAuditor>();
        var (plane, component) = Make(_ => RecordedComponent.Json("{}"), outbox);
        var entry = new AuditEntry("user", "user:ana", "design.saved", "design", "d1", "succeeded", DateTimeOffset.UnixEpoch);
        await plane.WriteAuditAsync(Ana.Workspace, entry, Ct);
        await outbox.Received(1).RecordAsync(Ana.Workspace, entry, Arg.Any<CancellationToken>());
        component.Requests.Should().BeEmpty("Prism-Agents has no route that takes audit records");

        var (bare, _) = Make(_ => RecordedComponent.Json("{}"));
        await FluentActions.Awaiting(async () => await bare.WriteAuditAsync(null, entry, Ct)).Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.PlaneUnsupported);
    }

    [Fact]
    public async Task What_has_no_route_is_unsupported()
    {
        var (plane, component) = Make(_ => RecordedComponent.Json("{}"));
        var sandbox = new Plans.SandboxPlan("default", "h") { Isolation = "SharedKernel" };
        var unsupported = new Func<Task>[]
        {
            async () => await plane.QueryAuditAsync(Ana, new AuditQuery(), Ct),
            async () => await plane.VerifyAuditAsync(Ana, new AuditRange(), Ct),
            async () => await plane.ExportAuditAsync(Ana, new AuditRange(), Stream.Null, Ct),
            async () => await plane.ProbeSandboxAsync(Ana, sandbox, Ct),
            async () => await plane.RunInSandboxAsync(Ana, sandbox, new SandboxRunRequest("python", "print(1)"), Ct),
            async () => await plane.ListMcpToolsAsync(Ana, new AgentMcpServer("files", new Uri("https://mcp.example/")), Ct),
        };
        foreach (var call in unsupported)
        {
            (await call.Should().ThrowAsync<PlaneException>()).Which.Error.Code.Should().Be(StudioErrors.PlaneUnsupported);
        }

        component.Requests.Should().BeEmpty();
        plane.Component.Should().Be(Components.Agents);
        plane.IsAvailable.Should().BeTrue();
        (await plane.CheckAsync(Ct)).Reachable.Should().BeTrue();
    }

    /// <summary>A body that gives its text, then never ends, as a live stream of events does.</summary>
    private sealed class EndlessStream(string text) : Stream
    {
        private readonly MemoryStream _head = new(System.Text.Encoding.UTF8.GetBytes(text));

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override void Flush()
        {
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            var read = await _head.ReadAsync(buffer, cancellationToken);
            if (read > 0)
            {
                return read;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
