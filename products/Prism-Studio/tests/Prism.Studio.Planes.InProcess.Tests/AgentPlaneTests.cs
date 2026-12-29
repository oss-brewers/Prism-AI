using System.Security.Claims;
using System.Text.Json;
using Microsoft.Extensions.AI;
using NSubstitute;
using Prism.Agents;
using Prism.Agents.Audit;
using Prism.Agents.Events;
using Prism.Agents.Hosting;
using Prism.Agents.Runs;
using Prism.Agents.Sandbox;
using Prism.Agents.Storage;
using Prism.Agents.Tenancy;
using Prism.Studio.Canvas;
using Prism.Studio.Planes;
using Prism.Studio.Planes.InProcess;
using Prism.Studio.Plans;
using AgentsRunId = Prism.Agents.RunId;
using AgentsSessionId = Prism.Agents.SessionId;
using ComponentAuditRange = Prism.Agents.Storage.AuditRange;
using ComponentAuditVerification = Prism.Agents.Storage.AuditVerification;
using StudioApprovalDecision = Prism.Studio.Planes.ApprovalDecision;

namespace Prism.Studio.Planes.InProcess.Tests;

/// <summary>The agent plane over substituted Prism-Agents services.</summary>
public sealed class AgentPlaneTests
{
    private readonly ITenantAdministration _tenants = Substitute.For<ITenantAdministration>();
    private readonly IAgentRunner _runner = Substitute.For<IAgentRunner>();
    private readonly IRunHost _host = Substitute.For<IRunHost>();
    private readonly IRunControl _control = Substitute.For<IRunControl>();
    private readonly IRunReader _reader = Substitute.For<IRunReader>();
    private readonly IAuditWriter _auditWriter = Substitute.For<IAuditWriter>();
    private readonly IAuditReader _auditReader = Substitute.For<IAuditReader>();
    private readonly List<ISandboxProvider> _sandboxes = [];
    private static readonly Principal Ana = new Principal(new WorkspaceId("acme"), "user:ana", PrincipalKind.User) { Groups = ["ops"] };
    private static readonly TenantId Acme = new("acme");
    private static readonly AgentsRunId Run1 = new("run_1");
    private static readonly CancellationToken Ct = CancellationToken.None;

    private InProcessAgentPlane Plane => new(new AgentServices(_tenants, _runner, _host, _control, _reader, _auditWriter, _auditReader, _sandboxes), TimeProvider.System);

    private static RunRecord Record(RunStatus status, string id = "run_1") => new()
    {
        Tenant = Acme,
        Id = new AgentsRunId(id),
        RootRun = new AgentsRunId(id),
        Session = new AgentsSessionId("ses_1"),
        AgentName = "helper",
        AgentVersion = "1",
        ConfigHash = "h",
        Limits = RunLimits.Default,
        Status = status,
        StatusAt = DateTimeOffset.UnixEpoch,
        CreatedAt = DateTimeOffset.UnixEpoch,
        ProjectedSequence = 4,
    };

    private static PendingRequest Approval(string id, params string[] assignees) => new(id, PendingRequestKind.Approval)
    {
        Tool = "delete",
        CallId = "c1",
        Approval = new Prism.Agents.Approvals.ApprovalTerms
        {
            Subject = "tool:delete",
            Rule = "r1",
            Approvers = new Prism.Agents.Approvals.ApproverRules { Assignees = assignees },
            ExpiresAt = DateTimeOffset.UnixEpoch.AddDays(1),
        },
    };

    private static TenantSettingsVersion Settings(int version, TenantSettings settings) =>
        new() { Tenant = Acme, Version = version, Settings = settings, ChangedBy = "x", ChangedAt = DateTimeOffset.UnixEpoch };

    private static AgentException NotFound() => new(new AgentError("tenant.not_found", Agents.ErrorKind.NotFound, "none", false));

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
        Plane.Component.Should().Be(ComponentPermissions.Agents);
        Plane.IsAvailable.Should().BeTrue();
        (await Plane.CheckAsync(Ct)).Supported.Should().BeTrue();
    }

    [Fact]
    public async Task A_tenant_is_created_only_when_it_does_not_exist()
    {
        _tenants.ReadSettingsAsync(Arg.Any<ClaimsPrincipal>(), Acme, null, Ct).Returns(Settings(1, new TenantSettings()));
        await Plane.EnsureTenantAsync(Ana, Ct);
        await _tenants.DidNotReceiveWithAnyArgs().CreateAsync(default!, default, default!, default);

        _tenants.ReadSettingsAsync(Arg.Any<ClaimsPrincipal>(), Acme, null, Ct).Returns<TenantSettingsVersion?>(_ => throw NotFound());
        await Plane.EnsureTenantAsync(Ana, Ct);
        await _tenants.Received(1).CreateAsync(Arg.Any<ClaimsPrincipal>(), Acme, Arg.Is<NewTenant>(t => t.DisplayName == "acme"), Ct);

        // Made by another call meanwhile: not a failure.
        _tenants.CreateAsync(Arg.Any<ClaimsPrincipal>(), Acme, Arg.Any<NewTenant>(), Ct)
            .Returns<TenantRecord>(_ => throw new AgentException(new AgentError("tenant.exists", Agents.ErrorKind.Conflict, "exists", false)));
        await Plane.EnsureTenantAsync(Ana, Ct);
    }

    [Fact]
    public async Task Settings_without_a_tenant_document_are_the_defaults_at_version_zero_and_an_update_keeps_the_rest()
    {
        _tenants.ReadSettingsAsync(Arg.Any<ClaimsPrincipal>(), Acme, null, Ct).Returns((TenantSettingsVersion?)null);
        var settings = await Plane.GetTenantSettingsAsync(Ana, Ct);
        settings.Version.Should().Be(0);
        settings.Value.Tools.MaxRisk.Should().Be("Destructive");

        _tenants.UpdateSettingsAsync(Arg.Any<ClaimsPrincipal>(), Acme, Arg.Any<TenantSettings>(), 0, Ct).Returns(c => Settings(1, c.ArgAt<TenantSettings>(2)));
        var written = await Plane.UpdateTenantSettingsAsync(Ana, settings.Value with { AllowUriInput = true }, 0, Ct);
        written.Version.Should().Be(1);
        written.Value.AllowUriInput.Should().BeTrue();

        await Plane.UpdateApprovalPolicyAsync(Ana, new AgentApprovalPolicy { Rules = [new AgentApprovalRule("tool:x") { Mode = "Autonomous" }] }, Ct);
        await _tenants.Received().UpdateApprovalPolicyAsync(Arg.Any<ClaimsPrincipal>(), Acme,
            Arg.Is<Prism.Agents.Approvals.TenantApprovalPolicy>(p => p.Rules.Single().Mode == Prism.Agents.Approvals.ApprovalOverrideMode.Autonomous), Ct);
    }

    [Fact]
    public async Task A_run_is_started_with_studios_identifier_as_the_workspaces_caller()
    {
        _runner.StartAsync(Arg.Any<RunRequest>(), Ct).Returns(c => new RunHandle(Run1, Acme, new AgentsSessionId("ses_9"), _host, _ => default, TimeProvider.System));
        var started = await Plane.StartRunAsync(Ana, new AgentRunStart("helper", "1", new RunId("run_1"))
        {
            Input = [new ChatMessage(ChatRole.User, "hi")],
            Session = "ses_9",
            User = "ana",
            Detached = true,
            DryRun = true,
            Limits = new LimitSettings { MaxSteps = 3 },
            IdempotencyKey = "k",
            Metadata = new Dictionary<string, string> { ["prism.studio.app"] = "a" },
        }, Ct);
        started.Should().Be(new AgentRunStarted(new RunId("run_1"), "ses_9"));
        await _runner.Received().StartAsync(Arg.Is<RunRequest>(r =>
            r.Agent == "helper" && r.AgentVersion == "1" && r.Run == Run1 && r.Tenant == Acme && r.Session == new AgentsSessionId("ses_9") && r.User!.Id.Value == "ana"
            && r.Mode == RunStartMode.Detached && r.DryRun && r.Limits!.MaxSteps == 3 && r.Limits.MaxTokens == RunLimits.Default.MaxTokens && r.IdempotencyKey == "k"
            && r.WhenSessionBusy == SessionBusyBehavior.Refuse && r.Caller!.FindFirst("tenant_id")!.Value == "acme" && r.Metadata["prism.studio.app"] == "a"), Ct);

        await Plane.StartRunAsync(Ana, new AgentRunStart("helper", "1", new RunId("run_2")), Ct);
        await _runner.Received().StartAsync(Arg.Is<RunRequest>(r => r.Limits == null && r.Session == null && r.User == null && r.Mode == RunStartMode.Interactive), Ct);
    }

    [Fact]
    public async Task A_runs_state_carries_what_it_waits_for_and_a_run_of_nobody_is_null()
    {
        (await Plane.GetRunAsync(Ana, new RunId("run_1"), Ct)).Should().BeNull();
        await FluentActions.Awaiting(async () => await Plane.GetPendingAsync(Ana, new RunId("run_1"), Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.NotFound);

        _reader.GetAsync(Arg.Any<ClaimsPrincipal>(), Run1, Ct).Returns(Record(RunStatus.WaitingForApproval));
        var info = await Plane.GetRunAsync(Ana, new RunId("run_1"), Ct);
        info!.Status.Should().Be("WaitingForApproval");
        info.LastSequence.Should().Be(4);
        info.Pending.Should().BeEmpty();

        _host.GetStateAsync(Acme, Run1, Ct).Returns(new RunHostState(Run1, RunStatus.WaitingForApproval, DateTimeOffset.UnixEpoch, "h", 6, [Approval("a1", "group:ops")]));
        var pending = await Plane.GetPendingAsync(Ana, new RunId("run_1"), Ct);
        pending.Should().ContainSingle().Which.Should().Match<PendingItem>(p => p.Id == "a1" && p.Kind == PendingKind.ToolApproval && p.Policy == "r1"
            && p.Assignees.Single() == "group:ops" && p.Request.GetProperty("tool").GetString() == "delete");
        (await Plane.GetRunAsync(Ana, new RunId("run_1"), Ct))!.LastSequence.Should().Be(6);
    }

    [Fact]
    public async Task Events_are_passed_on_uninterpreted_and_a_transient_one_has_no_sequence()
    {
        RunEvent[] events =
        [
            new RunStartedEvent { Run = Run1, RootRun = Run1, Agent = "helper", At = DateTimeOffset.UnixEpoch, Sequence = 1, AgentVersion = "1", Session = new AgentsSessionId("ses_1") },
            new ContentDeltaEvent { Run = Run1, RootRun = Run1, Agent = "helper", At = DateTimeOffset.UnixEpoch, Text = "he" },
        ];
        _reader.ReadEventsAsync(Arg.Any<ClaimsPrincipal>(), Run1, 0, true, Arg.Any<CancellationToken>()).Returns(Stream(events));
        var read = await Plane.ReadEventsAsync(Ana, new RunId("run_1"), 0, follow: true, includeTree: false, Ct).ToListAsync(Ct);
        read.Select(e => (e.Sequence, e.Type)).Should().Equal((1L, "run.started"), (null, "content.delta"));
        read[0].Payload.GetProperty("agentVersion").GetString().Should().Be("1");
        read[1].Payload.GetProperty("text").GetString().Should().Be("he");
        read[0].Run.Should().Be(new RunId("run_1"));

        // A tree is read only once the reader has found the run as the caller.
        await FluentActions.Awaiting(async () => await Plane.ReadEventsAsync(Ana, new RunId("run_x"), 0, false, includeTree: true, Ct).ToListAsync(Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.NotFound);
        await _runner.DidNotReceiveWithAnyArgs().AttachAsync(default, default, default);
    }

    [Fact]
    public async Task A_runs_record_carries_its_tool_calls_its_passages_its_error_and_its_trace_and_a_run_of_nobody_is_null()
    {
        (await Plane.GetRunRecordAsync(Ana, new RunId("run_1"), Ct)).Should().BeNull();

        var failed = Record(RunStatus.Failed) with
        {
            Error = new AgentError("tool.denied_by_policy", Agents.ErrorKind.Forbidden, "Refused.", false, Metadata: new Dictionary<string, object?> { ["rule"] = "tools.maxRisk", ["limit"] = null }),
            TraceParent = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01",
            DryRun = true,
            InputTokens = 10,
            OutputTokens = 2,
            Cost = 0.5m,
            Currency = "USD",
        };
        _reader.GetAsync(Arg.Any<ClaimsPrincipal>(), Run1, Ct).Returns(failed);
        _reader.ReadToolCallsAsync(Arg.Any<ClaimsPrincipal>(), Run1, Ct).Returns([new ToolCallView
        {
            Tenant = Acme, Run = Run1, Step = 1, CallId = "c1", Tool = "lookup", Arguments = JsonElement.Parse("""{"id":1}"""), ArgumentsSha256 = new string('a', 64),
            EffectiveArguments = JsonElement.Parse("""{"id":2}"""), Result = JsonElement.Parse("""{"ok":true}"""), State = ToolCallState.Completed, Attempts = 2,
        }]);
        _reader.GetResultAsync(Arg.Any<ClaimsPrincipal>(), Run1, Ct).Returns(new Agents.Runs.RunResult
        {
            Run = Run1,
            Status = RunStatus.Failed,
            EndReason = RunEndReason.ToolFailed,
            ModelCalls = [],
            Usage = UsageTotals.None,
            Events = Stream<RunEvent>(),
            Sources = [new Agents.Knowledge.SourceReference(1, "policies", "doc-1", "Refunds.pdf", "chunk-1", [3], null, 0.8, null) { Step = 1, Origin = "knowledge" }],
        });

        var record = (await Plane.GetRunRecordAsync(Ana, new RunId("run_1"), Ct))!;

        (record.Agent, record.Status, record.DryRun, record.Cost).Should().Be(("helper", "Failed", true, 0.5m));
        record.ToolCalls.Single().Should().Match<AgentToolCallRecord>(c => c.CallId == "c1" && c.Arguments!.Value.GetProperty("id").GetInt32() == 2
            && c.Result!.Value.GetProperty("ok").GetBoolean() && c.State == "Completed" && c.Attempts == 2);
        record.Sources.Single().Should().Match<AgentSourceRecord>(s => s.DocumentName == "Refunds.pdf" && s.Score == 0.8 && s.Step == 1 && s.Pages.Single() == 3);
        record.Error!.Code.Should().Be("tool.denied_by_policy");
        record.Error.Metadata.Should().Equal(new Dictionary<string, string> { ["rule"] = "tools.maxRisk" });
        record.TraceParent.Should().StartWith("00-4bf92f35");

        // A run that has not ended has no passages yet, and its journal is not asked for them.
        _reader.GetAsync(Arg.Any<ClaimsPrincipal>(), Run1, Ct).Returns(Record(RunStatus.Running));
        _reader.ClearReceivedCalls();
        (await Plane.GetRunRecordAsync(Ana, new RunId("run_1"), Ct))!.Sources.Should().BeEmpty();
        await _reader.DidNotReceiveWithAnyArgs().GetResultAsync(default!, default, default);
    }

    [Fact]
    public async Task Answers_decisions_and_control_go_to_the_run_control_as_the_caller()
    {
        var run = new RunId("run_1");
        var answer = JsonElement.Parse("{\"pick\":1}");
        await Plane.AnswerAsync(Ana, run, "q1", answer, Ct);
        await _control.Received().AnswerAsync(Arg.Any<ClaimsPrincipal>(), Run1, "q1", answer, Ct);

        await Plane.DecideAsync(Ana, run, "a1", new StudioApprovalDecision(ApprovalVerdict.Approve, "user:ana") { Reason = "ok" }, Ct);
        await Plane.DecideAsync(Ana, run, "a2", new StudioApprovalDecision(ApprovalVerdict.Reject, "user:ana"), Ct);
        await Plane.DecideAsync(Ana, run, "a3", new StudioApprovalDecision(ApprovalVerdict.ApproveWithModification, "user:ana") { Modified = answer }, Ct);
        await _control.Received().DecideAsync(Arg.Is<ClaimsPrincipal>(c => c.FindAll("role").Any(r => r.Value == "ops")), Run1, "a1",
            Arg.Is<ApprovalOutcome>(o => o.Decision == Prism.Agents.Hosting.ApprovalDecision.Approved && o.Reason == "ok"), Ct);
        await _control.Received().DecideAsync(Arg.Any<ClaimsPrincipal>(), Run1, "a2", Arg.Is<ApprovalOutcome>(o => o.Decision == Prism.Agents.Hosting.ApprovalDecision.Rejected), Ct);
        await _control.Received().DecideAsync(Arg.Any<ClaimsPrincipal>(), Run1, "a3", Arg.Is<ApprovalOutcome>(o => o.EditedArguments != null), Ct);
        await FluentActions.Awaiting(async () => await Plane.DecideAsync(Ana, run, "a4", new StudioApprovalDecision(ApprovalVerdict.ApproveWithModification, "user:ana"), Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == PlaneErrors.InvalidRequest);

        await Plane.CancelAsync(Ana, run, "stop", Ct);
        await Plane.SuspendAsync(Ana, run, "pause", Ct);
        await Plane.ResumeAsync(Ana, run, "go", Ct);
        await _control.Received().CancelAsync(Arg.Any<ClaimsPrincipal>(), Run1, "stop", Ct);
        await _control.Received().SuspendAsync(Arg.Any<ClaimsPrincipal>(), Run1, "pause", Ct);
        await _control.Received().ResumeAsync(Arg.Any<ClaimsPrincipal>(), Run1, "go", Ct);
    }

    [Fact]
    public async Task Approvals_are_listed_from_the_waiting_runs_and_filtered_by_assignee()
    {
        var run2 = new AgentsRunId("run_2");
        _reader.ListAsync(Arg.Any<ClaimsPrincipal>(), Arg.Is<RunQuery>(q => q.Status == RunStatus.WaitingForApproval), Ct).Returns(new Page<RunRecord>([Record(RunStatus.WaitingForApproval)], null));
        _reader.ListAsync(Arg.Any<ClaimsPrincipal>(), Arg.Is<RunQuery>(q => q.Status == RunStatus.WaitingForInput), Ct).Returns(new Page<RunRecord>([Record(RunStatus.WaitingForInput, "run_2")], null));
        _reader.GetAsync(Arg.Any<ClaimsPrincipal>(), Run1, Ct).Returns(Record(RunStatus.WaitingForApproval));
        _reader.GetAsync(Arg.Any<ClaimsPrincipal>(), run2, Ct).Returns(Record(RunStatus.WaitingForInput, "run_2"));
        _host.GetStateAsync(Acme, Run1, Ct).Returns(new RunHostState(Run1, RunStatus.WaitingForApproval, DateTimeOffset.UnixEpoch, "h", 1, [Approval("a1", "group:ops")]));
        _host.GetStateAsync(Acme, run2, Ct).Returns(new RunHostState(run2, RunStatus.WaitingForInput, DateTimeOffset.UnixEpoch.AddSeconds(1), "h", 1,
            [new PendingRequest("q1", PendingRequestKind.Input) { Question = "Which?" }]));

        (await Plane.ListApprovalsAsync(Ana, new ApprovalQuery(), Ct)).Select(p => p.Id).Should().Equal("a1", "q1");
        (await Plane.ListApprovalsAsync(Ana, new ApprovalQuery { Assignees = ["group:finance"] }, Ct)).Select(p => p.Id).Should().Equal("q1");
        (await Plane.ListApprovalsAsync(Ana, new ApprovalQuery { Run = new RunId("run_1") }, Ct)).Select(p => p.Id).Should().Equal("a1");
        (await Plane.ListApprovalsAsync(Ana, new ApprovalQuery { Run = new RunId("run_9") }, Ct)).Should().BeEmpty();
    }

    [Fact]
    public async Task Audit_is_written_to_the_workspaces_chain_or_the_systems()
    {
        var entry = new AuditEntry("user", "user:ana", "design.publish", "design", "d1", "succeeded", DateTimeOffset.UnixEpoch) { Run = new RunId("run_1"), TraceId = "t" };
        await Plane.WriteAuditAsync(new WorkspaceId("acme"), entry, Ct);
        await Plane.WriteAuditAsync(null, entry, Ct);
        await _auditWriter.Received().WriteAsync(Acme, Arg.Is<AuditRecordDraft>(d => d.Action == "design.publish" && d.Run == Run1 && d.TraceId == "t"), Ct);
        await _auditWriter.Received().WriteAsync(TenantId.System, Arg.Any<AuditRecordDraft>(), Ct);
    }

    [Fact]
    public async Task Audit_is_read_a_page_at_a_time_verified_and_exported()
    {
        AuditRecord Rec(long sequence) => new()
        {
            Tenant = Acme,
            Sequence = sequence,
            Id = $"a{sequence}",
            ActorKind = "user",
            ActorId = "user:ana",
            Action = "x",
            TargetKind = "t",
            TargetId = "i",
            Outcome = "succeeded",
            At = DateTimeOffset.UnixEpoch,
            PrevHash = "p",
            Hash = $"h{sequence}",
            Run = Run1,
        };
        _auditReader.ReadAsync(Arg.Any<ClaimsPrincipal>(), Acme, Arg.Any<ComponentAuditRange>(), Ct).Returns(Stream(Rec(1), Rec(2), Rec(3)));
        var page = await Plane.QueryAuditAsync(Ana, new AuditQuery { Limit = 2, Action = "x", Run = new RunId("run_1") }, Ct);
        page.Records.Select(r => r.Sequence).Should().Equal(1, 2);
        page.NextSequence.Should().Be(3);
        page.Records[0].Entry.Run.Should().Be(new RunId("run_1"));
        _ = _auditReader.Received().ReadAsync(Arg.Any<ClaimsPrincipal>(), Acme, Arg.Is<ComponentAuditRange>(r => r.Action == "x" && r.Run == Run1), Ct);

        _auditReader.ReadSystemAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<ComponentAuditRange>(), Ct).Returns(Stream(Rec(1)));
        (await Plane.QueryAuditAsync(Ana, new AuditQuery { System = true }, Ct)).NextSequence.Should().BeNull();

        _auditReader.VerifyAsync(Arg.Any<ClaimsPrincipal>(), Acme, Arg.Any<ComponentAuditRange>(), Ct).Returns(new ComponentAuditVerification(false, 5, 4, "hash"));
        _auditReader.VerifySystemAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<ComponentAuditRange>(), Ct).Returns(new ComponentAuditVerification(true, 9));
        (await Plane.VerifyAuditAsync(Ana, new Planes.AuditRange(), Ct)).Should().Be(new Planes.AuditVerification(false, 5) { FirstBrokenSequence = 4, Reason = "hash" });
        (await Plane.VerifyAuditAsync(Ana, new Planes.AuditRange { System = true }, Ct)).Intact.Should().BeTrue();

        using var stream = new MemoryStream();
        await Plane.ExportAuditAsync(Ana, new Planes.AuditRange(), stream, Ct);
        await Plane.ExportAuditAsync(Ana, new Planes.AuditRange { System = true }, stream, Ct);
        await _auditReader.Received().ExportAsync(Arg.Any<ClaimsPrincipal>(), Acme, Arg.Any<ComponentAuditRange>(), stream, Ct);
        await _auditReader.Received().ExportSystemAsync(Arg.Any<ClaimsPrincipal>(), Arg.Any<ComponentAuditRange>(), stream, Ct);
    }

    [Fact]
    public async Task Deletions_are_the_components_operations()
    {
        var operation = OperationId.New(TimeProvider.System);
        _tenants.DeleteSessionAsync(Arg.Any<ClaimsPrincipal>(), Acme, new AgentsSessionId("ses_1"), Ct).Returns(operation);
        _tenants.DeleteUserDataAsync(Arg.Any<ClaimsPrincipal>(), Acme, new UserId("ana"), Ct).Returns(operation);
        _tenants.RequestDeletionAsync(Arg.Any<ClaimsPrincipal>(), Acme, Ct).Returns(operation);
        var expected = new OperationRef(ComponentPermissions.Agents, operation.Value);
        (await Plane.DeleteSessionAsync(Ana, "ses_1", Ct)).Should().Be(expected);
        (await Plane.DeleteUserDataAsync(Ana, "ana", Ct)).Should().Be(expected);
        (await Plane.DeleteTenantAsync(Ana, Ct)).Should().Be(expected);
    }

    [Fact]
    public async Task A_sandbox_is_probed_and_run_once_and_without_a_provider_it_is_unsupported()
    {
        var plan = new SandboxPlan("default", "h") { Isolation = "SharedKernel", AllowedDestinations = ["pypi.org:443"] };
        await FluentActions.Awaiting(async () => await Plane.ProbeSandboxAsync(Ana, plan, Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.PlaneUnsupported);

        var provider = Substitute.For<ISandboxProvider>();
        var box = Substitute.For<ISandbox>();
        provider.ProbeIsolationAsync(Ct).Returns(SandboxIsolation.UserSpaceKernel);
        provider.CheckHealthAsync(Ct).Returns(new SandboxHealth(true, "fine"));
        provider.AcquireAsync(Arg.Any<SandboxSpec>(), Ct).Returns(box);
        box.ExecuteAsync(Arg.Any<SandboxRequest>(), Ct).Returns(new SandboxExecution(0, "out", "", JsonElement.Parse("1"), TimeSpan.FromSeconds(1), false, true));
        _sandboxes.Add(provider);

        (await Plane.ProbeSandboxAsync(Ana, plan, Ct)).Should().Be(new SandboxProbeResult("UserSpaceKernel", true) { Detail = "fine" });
        (await Plane.ProbeSandboxAsync(Ana, plan with { Isolation = "VirtualMachine" }, Ct)).Healthy.Should().BeFalse();

        var result = await Plane.RunInSandboxAsync(Ana, plan with { Limits = JsonElement.Parse("{\"wallClock\":\"00:00:05\"}") }, new SandboxRunRequest("python", "print(1)"), Ct);
        result.StandardOutput.Should().Be("out");
        result.OutputTruncated.Should().BeTrue();
        await provider.Received().AcquireAsync(Arg.Is<SandboxSpec>(s => s.Tenant == Acme && s.Language == "python" && s.MinimumIsolation == SandboxIsolation.SharedKernel
            && s.Network.Destinations.Single().Host == "pypi.org" && s.Limits.WallClock == TimeSpan.FromSeconds(5)), Ct);
        await box.Received().DisposeAsync();

        await Plane.RunInSandboxAsync(Ana, plan with { AllowedDestinations = [] }, new SandboxRunRequest("python", "1"), Ct);
        await provider.Received().AcquireAsync(Arg.Is<SandboxSpec>(s => s.Network.IsClosed && s.Limits == SandboxLimits.Default), Ct);
        await FluentActions.Awaiting(async () => await Plane.RunInSandboxAsync(Ana, plan with { AllowedDestinations = ["nowhere"] }, new SandboxRunRequest("python", "1"), Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == PlaneErrors.InvalidRequest);
    }
}
