using System.Text.Json;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;
using Prism.Studio.Planes;
using Prism.Studio.Plans;

namespace Prism.Studio.Testing.Tests;

/// <summary>What the fakes do beyond the contract suites, which they pass with the real bindings (tests/Prism.Studio.Contract.Tests).</summary>
public sealed class FakeModelPlaneTests
{
    private static readonly string[] All = ["gateway.settings.read", "gateway.settings.write", "gateway.connections.check", "gateway.usage.read",
        "gateway.usage.read_all_tenants", "gateway.tenants.delete", "gateway.tenants.export"];
    private static readonly Principal Ana = new Principal(new WorkspaceId("acme"), "user:ana", PrincipalKind.User).WithPermissions(All);
    private static readonly Principal Bob = new Principal(new WorkspaceId("globex"), "user:bob", PrincipalKind.User).WithPermissions(All);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static UsageRecordView Call(string id, string model, int day, decimal? cost) => new(id, "Chat", "openai", model)
    {
        InputTokens = 10,
        OutputTokens = 5,
        Cost = cost,
        Currency = "USD",
        Feature = "studio.run",
        OccurredAt = DateTimeOffset.UnixEpoch.AddDays(day),
        Duration = TimeSpan.FromSeconds(1),
        RunId = "run_" + id,
    };

    [Fact]
    public async Task The_catalogue_routes_and_prices_are_what_the_test_declares()
    {
        var plane = new FakeModelPlane().AddModel(new ModelInfo("openai/gpt", "Chat"), 0.01m).AddModel(new ModelInfo("openai/mini", "Chat"));
        (await plane.ListModelsAsync(Ana, "openai", Ct)).Select(m => m.Reference).Should().Equal("openai/gpt", "openai/mini");
        (await plane.EstimateCostAsync(Ana, "openai/gpt", 500, 500, Ct)).Should().Be(0.01m);
        (await plane.EstimateCostAsync(Ana, "openai/mini", 1, 1, Ct)).Should().BeNull();
        (await plane.ResolveAsync(Ana, "openai/gpt", Ct))!.Models.Should().ContainSingle();
        (await plane.ResolveAsync(Ana, "route:fast", Ct)).Should().BeNull();

        await plane.UpdateSettingsAsync(Ana, new ModelSettings
        {
            Routes = new Dictionary<string, IReadOnlyList<string>> { ["fast"] = ["openai/mini", "openai/gpt"] },
            Defaults = new Dictionary<string, string> { ["chat"] = "openai/gpt" },
            Connections = new Dictionary<string, ModelConnection> { ["local"] = new() },
        }, 0, Ct);
        (await plane.ResolveAsync(Ana, "route:fast", Ct))!.Models.Select(m => m.Reference).Should().Equal("openai/mini", "openai/gpt");
        (await plane.ResolveAsync(Ana, "default:chat", Ct))!.Models.Single().Reference.Should().Be("openai/gpt");
        (await plane.ResolveAsync(Ana, "default:embedding", Ct)).Should().BeNull();
        (await plane.CheckConnectionAsync(Ana, "openai", Ct)).Reachable.Should().BeTrue();
        (await plane.CheckConnectionAsync(Ana, "local", Ct)).ModelsFound.Should().Be(0);
        (await plane.CheckConnectionAsync(Ana, "nowhere", Ct)).ErrorCode.Should().Be("connection.unknown");
    }

    [Fact]
    public async Task Usage_is_summed_by_dimension_and_paged_for_the_workspace()
    {
        var plane = new FakeModelPlane()
            .RecordUsage(Ana.Workspace, Call("1", "gpt", 0, 1m)).RecordUsage(Ana.Workspace, Call("2", "gpt", 1, 2m))
            .RecordUsage(Ana.Workspace, Call("3", "local", 1, null)).RecordUsage(Bob.Workspace, Call("4", "gpt", 0, 9m));
        var range = new UsageSumRequest { From = DateTimeOffset.UnixEpoch, To = DateTimeOffset.UnixEpoch.AddDays(7), GroupBy = ["model"] };
        var sums = await plane.SumUsageAsync(Ana, range, Ct);
        sums.Single(s => s.Group["model"] == "gpt").Cost.Should().Be(3m);
        sums.Single(s => s.Group["model"] == "local").Cost.Should().BeNull();
        // Across workspaces as Prism Gateway's authoriser in Studio's host allows it: to a system caller only (T11.3).
        var system = new Principal(new WorkspaceId("acme"), "system:usage", PrincipalKind.System).WithPermissions(All);
        (await plane.SumUsageAsync(system, range with { AllWorkspaces = true, GroupBy = ["day", "connection", "feature", "kind", "outcome", "run", "other"] }, Ct))
            .Sum(s => s.Calls).Should().Be(4);
        (await plane.SumUsageAsync(system, range with { AllWorkspaces = true, GroupBy = ["tenant"] }, Ct)).Select(s => (s.Group["tenant"], s.Calls))
            .Should().BeEquivalentTo([("acme", 3L), ("globex", 1L)]);
        await FluentActions.Awaiting(async () => await plane.SumUsageAsync(Ana, range with { AllWorkspaces = true }, Ct)).Should().ThrowAsync<PlaneException>();
        await FluentActions.Awaiting(async () => await plane.SumUsageAsync(Ana, range with { GroupBy = ["tenant"] }, Ct)).Should().ThrowAsync<PlaneException>();
        sums.Single(s => s.Group["model"] == "gpt").PricedCost.Should().Be(3m);
        sums.Single(s => s.Group["model"] == "local").PricedCost.Should().BeNull("no call of it had a price");
        (await plane.SumUsageAsync(Ana, range with { Model = "local", Connection = "openai", Feature = "studio.run", RunId = "run_3" }, Ct)).Single().Calls.Should().Be(1);

        var first = await plane.QueryUsageAsync(Ana, new UsageQueryRequest { From = range.From, To = range.To, PageSize = 2 }, Ct);
        first.Records.Select(r => r.Id).Should().Equal("1", "2");
        var second = await plane.QueryUsageAsync(Ana, new UsageQueryRequest { From = range.From, To = range.To, PageSize = 2, Cursor = first.NextCursor }, Ct);
        second.Records.Select(r => r.Id).Should().Equal("3");
        second.NextCursor.Should().BeNull();
    }

    [Fact]
    public async Task Chat_clients_are_the_tests_and_asking_is_recorded()
    {
        var plane = new FakeModelPlane();
        await FluentActions.Awaiting(async () => await plane.GetChatClientAsync(Ana, "default:chat", "f", new ModelTags(), Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.PlaneUnsupported);
        var client = Substitute.For<IChatClient>();
        plane.ChatClients = _ => client;
        (await plane.GetChatClientAsync(Ana, "route:fast", "studio.run", new ModelTags { RunId = "run_1" }, Ct)).Should().BeSameAs(client);
        plane.ChatRequests.Should().HaveCount(2).And.Contain(r => r.Target == "route:fast" && r.Tags.RunId == "run_1");
    }

    [Fact]
    public async Task A_tenant_is_exported_and_deleted_and_quotas_keep_their_usage()
    {
        var plane = new FakeModelPlane().RecordUsage(Ana.Workspace, Call("1", "gpt", 0, 1m));
        await plane.UpdateSettingsAsync(Ana, new ModelSettings { RetentionDays = 3 }, 0, Ct);
        await plane.UpdateQuotasAsync(Ana, new ModelQuotas { CostPerDay = 2m }, Ct);
        (await plane.GetQuotasAsync(Ana, Ct)).CostPerDay.Should().Be(2m);
        using var stream = new MemoryStream();
        await plane.ExportTenantAsync(Ana, stream, Ct);
        JsonDocument.Parse(stream.ToArray()).RootElement.GetProperty("usage").GetArrayLength().Should().Be(1);
        (await plane.DeleteTenantAsync(Ana, Ct)).Removed.Should().Contain("settingsVersions", 1).And.Contain("usageRecords", 1);
        (await plane.GetSettingsAsync(Ana, Ct)).Should().BeNull();
    }

    [Fact]
    public async Task A_failure_is_thrown_by_every_member_and_permissions_can_be_waived()
    {
        var plane = new FakeModelPlane { Failure = new PlaneException(StudioErrors.Create(StudioErrors.PlaneUnavailable, "down")) };
        await FluentActions.Awaiting(async () => await plane.GetSettingsAsync(Ana, Ct)).Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.PlaneUnavailable);
        plane.Failure = null;
        plane.EnforcePermissions = false;
        var nobody = new Principal(new WorkspaceId("acme"), "user:x", PrincipalKind.User);
        (await plane.GetSettingsAsync(nobody, Ct)).Should().BeNull();
        plane.Health = new PlaneHealth(false, null, true);
        (await plane.CheckAsync(Ct)).Reachable.Should().BeFalse();
        plane.IsAvailable.Should().BeTrue();
    }
}

public sealed class FakeAgentPlaneTests
{
    private static readonly string[] All = ["tenants.manage", "settings.read", "settings.write", "policy.write", "runs.start", "runs.read", "runs.answer",
        "runs.cancel", "runs.suspend", "approvals.decide", "audit.read", "audit.verify", "audit.export", "data.delete"];
    private static readonly Principal Ana = new Principal(new WorkspaceId("acme"), "user:ana", PrincipalKind.User) { Groups = ["ops"] }.WithPermissions(All);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UnixEpoch);

    private FakeAgentPlane Plane() => new FakeAgentPlane(_time)
        .AddAgent(new FakeAgent("asker", "1") { Question = "Which one?" })
        .AddAgent(new FakeAgent("plain", "1") { Output = "hi" })
        .AddAgent(new FakeAgent("gated", "1") { ApprovalAssignees = ["user:ana"] });

    [Fact]
    public async Task A_question_is_answered_and_a_plain_run_completes_at_once()
    {
        var plane = Plane();
        var asked = new RunId("run_q");
        await plane.StartRunAsync(Ana, new AgentRunStart("asker", "1", asked) { User = "ana" }, Ct);
        var pending = await plane.GetPendingAsync(Ana, asked, Ct);
        pending.Single().Kind.Should().Be(PendingKind.Question);
        await plane.AnswerAsync(Ana, asked, pending[0].Id, JsonElement.Parse("1"), Ct);
        (await plane.GetRunAsync(Ana, asked, Ct))!.Status.Should().Be("Completed");
        await FluentActions.Awaiting(async () => await plane.AnswerAsync(Ana, asked, pending[0].Id, JsonElement.Parse("1"), Ct)).Should().ThrowAsync<PlaneException>();

        var plain = new RunId("run_p");
        var started = await plane.StartRunAsync(Ana, new AgentRunStart("plain", "1", plain) { Session = "ses_x" }, Ct);
        started.Session.Should().Be("ses_x");
        (await plane.StartRunAsync(Ana, new AgentRunStart("plain", "1", plain), Ct)).Session.Should().Be("ses_x");
        plane.StartOf(Ana.Workspace, plain)!.Session.Should().Be("ses_x");
        (await plane.ReadEventsAsync(Ana, plain, 0, false, false, Ct).ToListAsync(Ct)).Select(e => e.Type).Should().Equal("run.started", "run.completed");
    }

    [Fact]
    public async Task A_run_is_controlled_until_it_ends()
    {
        var plane = Plane();
        var run = new RunId("run_g");
        await plane.StartRunAsync(Ana, new AgentRunStart("gated", "1", run), Ct);
        await plane.SuspendAsync(Ana, run, "pause", Ct);
        (await plane.GetRunAsync(Ana, run, Ct))!.Status.Should().Be("Suspended");
        await plane.ResumeAsync(Ana, run, null, Ct);
        await plane.CancelAsync(Ana, run, "stop", Ct);
        var info = await plane.GetRunAsync(Ana, run, Ct);
        info!.Status.Should().Be("Cancelled");
        info.Pending.Should().BeEmpty();
        await FluentActions.Awaiting(async () => await plane.CancelAsync(Ana, run, null, Ct)).Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == "run.terminal");
        await FluentActions.Awaiting(async () => await plane.GetPendingAsync(Ana, new RunId("run_none"), Ct)).Should().ThrowAsync<PlaneException>();
    }

    [Fact]
    public async Task A_decision_is_checked_as_prism_agents_checks_it()
    {
        var plane = Plane();
        var run = new RunId("run_d");
        await plane.StartRunAsync(Ana, new AgentRunStart("gated", "1", run), Ct);
        var id = (await plane.GetPendingAsync(Ana, run, Ct)).Single().Id;
        await FluentActions.Awaiting(async () => await plane.DecideAsync(Ana, run, "other", new ApprovalDecision(ApprovalVerdict.Approve, "user:ana"), Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.NotFound);
        await FluentActions.Awaiting(async () => await plane.DecideAsync(Ana, run, id, new ApprovalDecision(ApprovalVerdict.ApproveWithModification, "user:ana"), Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == "studio.plane.invalid_request");
        (await plane.ListApprovalsAsync(Ana, new ApprovalQuery { Assignees = ["group:finance"] }, Ct)).Should().BeEmpty();
        (await plane.ListApprovalsAsync(Ana, new ApprovalQuery { Run = run }, Ct)).Should().ContainSingle();
        await plane.DecideAsync(Ana, run, id, new ApprovalDecision(ApprovalVerdict.ApproveWithModification, "user:ana") { Modified = JsonElement.Parse("{}") }, Ct);
        (await plane.GetRunAsync(Ana, run, Ct))!.Status.Should().Be("Completed");
    }

    [Fact]
    public async Task Settings_policy_audit_and_deletions_are_kept_by_workspace()
    {
        var plane = Plane();
        (await plane.GetTenantSettingsAsync(Ana, Ct)).Version.Should().Be(0);
        await plane.UpdateApprovalPolicyAsync(Ana, new AgentApprovalPolicy { Rules = [new AgentApprovalRule("tool:x")] }, Ct);
        (await plane.GetTenantSettingsAsync(Ana, Ct)).Value.Approvals.Rules.Should().ContainSingle();

        for (var i = 0; i < 3; i++)
        {
            await plane.WriteAuditAsync(Ana.Workspace, new AuditEntry("user", "user:ana", "a" + i, "t", "i", "succeeded", DateTimeOffset.UnixEpoch) { Run = new RunId("run_1") }, Ct);
        }

        await plane.WriteAuditAsync(null, new AuditEntry("system", "s", "sys", "t", "i", "succeeded", DateTimeOffset.UnixEpoch), Ct);
        var page = await plane.QueryAuditAsync(Ana, new AuditQuery { Limit = 2 }, Ct);
        page.Records.Select(r => r.Sequence).Should().Equal(1, 2);
        page.NextSequence.Should().Be(3);
        page.Records[1].Hash.Should().NotBe(page.Records[0].Hash);
        (await plane.QueryAuditAsync(Ana, new AuditQuery { Run = new RunId("run_1"), ToSequence = 1 }, Ct)).Records.Should().ContainSingle();
        (await plane.QueryAuditAsync(Ana, new AuditQuery { System = true }, Ct)).Records.Single().Entry.Action.Should().Be("sys");
        (await plane.VerifyAuditAsync(Ana, new AuditRange(), Ct)).Should().Be(new AuditVerification(true, 3));
        using var stream = new MemoryStream();
        await plane.ExportAuditAsync(Ana, new AuditRange(), stream, Ct);
        JsonDocument.Parse(stream.ToArray()).RootElement.GetArrayLength().Should().Be(3);

        await plane.StartRunAsync(Ana, new AgentRunStart("plain", "1", new RunId("run_s")) { Session = "ses_1", User = "ana" }, Ct);
        await plane.DeleteSessionAsync(Ana, "ses_1", Ct);
        (await plane.GetRunAsync(Ana, new RunId("run_s"), Ct)).Should().BeNull();
        await plane.StartRunAsync(Ana, new AgentRunStart("plain", "1", new RunId("run_u")) { User = "ana" }, Ct);
        await plane.DeleteUserDataAsync(Ana, "ana", Ct);
        (await plane.GetRunAsync(Ana, new RunId("run_u"), Ct)).Should().BeNull();
        await plane.DeleteTenantAsync(Ana, Ct);
        plane.Operations.Should().HaveCount(3).And.OnlyContain(o => o.Component == "prism-agents" && o.State == "Completed");
        (await plane.QueryAuditAsync(Ana, new AuditQuery(), Ct)).Records.Should().BeEmpty();
    }

    [Fact]
    public async Task The_sandbox_is_unsupported_unless_the_test_gives_one()
    {
        var plane = Plane();
        var plan = new SandboxPlan("default", "h") { Isolation = "UserSpaceKernel" };
        await FluentActions.Awaiting(async () => await plane.ProbeSandboxAsync(Ana, plan, Ct)).Should().ThrowAsync<PlaneException>()
            .Where(e => e.Error.Code == StudioErrors.PlaneUnsupported);
        await FluentActions.Awaiting(async () => await plane.RunInSandboxAsync(Ana, plan, new SandboxRunRequest("python", "1"), Ct)).Should().ThrowAsync<PlaneException>();
        plane.SandboxIsolation = "SharedKernel";
        (await plane.ProbeSandboxAsync(Ana, plan, Ct)).Healthy.Should().BeFalse();
        (await plane.ProbeSandboxAsync(Ana, plan with { Isolation = "SharedKernel" }, Ct)).Healthy.Should().BeTrue();
        (await plane.RunInSandboxAsync(Ana, plan, new SandboxRunRequest("python", "print(1)"), Ct)).StandardOutput.Should().Be("print(1)");
    }
}

public sealed class FakeRunPlaneTests
{
    private static readonly Principal Ana = new Principal(new WorkspaceId("acme"), "user:ana", PrincipalKind.User) { Groups = ["ops"] }
        .WithPermissions(["prism.workflow.approve", "prism.workflow.erase", "prism.workflow.erase-tenant"]);
    private static readonly Principal Vic = new(new WorkspaceId("acme"), "user:vic", PrincipalKind.User);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static FakeRunPlane Plane() => new FakeRunPlane(new FakeTimeProvider(DateTimeOffset.UnixEpoch))
        .AddWorkflow(new FakeWorkflow("plain", "1") { Result = JsonElement.Parse("{\"ok\":true}") })
        .AddWorkflow(new FakeWorkflow("gated", "1") { ApprovalAssignees = ["group:ops"] });

    [Fact]
    public async Task A_start_is_once_by_run_and_a_plain_instance_completes()
    {
        var plane = Plane();
        var started = await plane.StartAsync(Ana, new FlowRunStart("plain", "1", new RunId("run_1")), Ct);
        (await plane.StartAsync(Ana, new FlowRunStart("plain", "1", new RunId("run_1")), Ct)).Should().Be(started with { Duplicate = true });
        var info = await plane.GetAsync(Ana, started.InstanceId, Ct);
        info!.Status.Should().Be("Completed");
        info.Result!.Value.GetProperty("ok").GetBoolean().Should().BeTrue();
        (await plane.ReadEventsAsync(Ana, started.InstanceId, 1, false, Ct).ToListAsync(Ct)).Select(e => e.Type).Should().Equal("workflow.output", "workflow.terminated");
        await FluentActions.Awaiting(async () => await plane.CancelAsync(Ana, started.InstanceId, null, Ct)).Should().ThrowAsync<PlaneException>()
            .Where(e => e.Error.Code == "workflow.already_terminal");
        await FluentActions.Awaiting(async () => await plane.RespondAsync(Ana, started.InstanceId, "r1", JsonElement.Parse("{}"), Ct)).Should().ThrowAsync<PlaneException>();
    }

    [Fact]
    public async Task An_approval_step_is_decided_by_its_assignees_once()
    {
        var plane = Plane();
        var started = await plane.StartAsync(Ana, new FlowRunStart("gated", "1", new RunId("run_2")), Ct);
        var approval = (await plane.GetRequestsAsync(Ana, started.InstanceId, Ct)).Single();
        (await plane.ListApprovalsAsync(Ana, new ApprovalQuery { Assignees = ["group:ops"] }, Ct)).Should().ContainSingle();
        (await plane.ListApprovalsAsync(Ana, new ApprovalQuery { Run = new RunId("run_9") }, Ct)).Should().BeEmpty();
        // As Prism AI Workflow: a step that names its assignees is theirs, whatever permissions another holds.
        await FluentActions.Awaiting(async () => await plane.DecideAsync(Vic, approval.Id, new ApprovalDecision(ApprovalVerdict.Approve, "user:vic"), Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.InboxNotAssigned);
        var outsider = Ana with { Groups = [] };
        await FluentActions.Awaiting(async () => await plane.DecideAsync(outsider, approval.Id, new ApprovalDecision(ApprovalVerdict.Approve, "user:ana"), Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.InboxNotAssigned);
        await plane.DecideAsync(Ana, approval.Id, new ApprovalDecision(ApprovalVerdict.Approve, "user:ana"), Ct);
        (await plane.GetAsync(Ana, started.InstanceId, Ct))!.Status.Should().Be("Completed");
        await FluentActions.Awaiting(async () => await plane.DecideAsync(Ana, approval.Id, new ApprovalDecision(ApprovalVerdict.Approve, "user:ana"), Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.InboxAlreadyDecided);
        await FluentActions.Awaiting(async () => await plane.DecideAsync(Ana, "apr_none", new ApprovalDecision(ApprovalVerdict.Approve, "user:ana"), Ct))
            .Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.NotFound);

        var rejected = await plane.StartAsync(Ana, new FlowRunStart("gated", "1", new RunId("run_3")), Ct);
        var second = (await plane.GetRequestsAsync(Ana, rejected.InstanceId, Ct)).Single();
        await plane.DecideAsync(Ana, second.Id, new ApprovalDecision(ApprovalVerdict.Reject, "user:ana"), Ct);
        (await plane.GetAsync(Ana, rejected.InstanceId, Ct))!.Status.Should().Be("DeadStopped");
    }

    [Fact]
    public async Task Control_reruns_events_and_erasure()
    {
        var plane = Plane();
        var started = await plane.StartAsync(Ana, new FlowRunStart("gated", "1", new RunId("run_4")), Ct);
        await plane.SuspendAsync(Ana, started.InstanceId, null, Ct);
        await plane.ResumeAsync(Ana, started.InstanceId, null, Ct);
        await FluentActions.Awaiting(async () => await plane.EraseInstanceAsync(Ana, started.InstanceId, Ct)).Should().ThrowAsync<PlaneException>()
            .Where(e => e.Error.Code == "workflow.running");
        await plane.CancelAsync(Ana, started.InstanceId, "stop", Ct);
        (await plane.GetAsync(Ana, started.InstanceId, Ct))!.Status.Should().Be("Cancelled");

        var anew = await plane.RerunAsync(Ana, started.InstanceId, fromLastCheckpoint: false, Ct);
        anew.InstanceId.Should().NotBe(started.InstanceId);
        (await plane.RerunAsync(Ana, started.InstanceId, fromLastCheckpoint: true, Ct)).InstanceId.Should().Be(started.InstanceId);

        await plane.PublishEventAsync(Ana, "order.paid", "o1", JsonElement.Parse("{\"id\":1}"), Ct);
        plane.Published.Should().ContainSingle(p => p.Topic == "order.paid" && p.CorrelationKey == "o1");

        (await plane.EraseInstanceAsync(Ana, anew.InstanceId, Ct)).Removed.Should().ContainKey("events");
        (await plane.EraseTenantAsync(Ana, Ct)).Removed["instances"].Should().Be(1);
        (await plane.GetAsync(Ana, started.InstanceId, Ct)).Should().BeNull();
        await FluentActions.Awaiting(async () => await plane.EraseInstanceAsync(Vic, "x", Ct)).Should().ThrowAsync<PlaneException>();
    }
}

public sealed class FakeContextPlaneTests
{
    private static readonly Principal Ana = new(new WorkspaceId("acme"), "user:ana", PrincipalKind.User);
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_bound_workspace_reaches_its_binding_and_the_calls_are_recorded()
    {
        var plane = new FakeContextPlane { Catalogue = new ContextCatalogue() }.Bind(Ana.Workspace, "main");
        plane.IsAvailable.Should().BeTrue();
        plane.Component.Should().Be("prism-rag");
        plane.Bindings(Ana.Workspace).Should().Equal("main");
        plane.Bindings(new WorkspaceId("globex")).Should().BeEmpty();

        (await plane.GetCatalogueAsync(Ana, "main", Ct)).Should().BeSameAs(plane.Catalogue);
        (await plane.ValidateTemplatesAsync(Ana, "main", [], Ct)).Should().BeEmpty();
        (await plane.TestTemplateAsync(Ana, "main", null!, Ct)).Stages.Should().BeEmpty();
        (await plane.PublishAsync(Ana, "main", new ContextPlan { Binding = "main" }, Ct)).Templates.Should().BeEmpty();
        await plane.ActivateAsync(Ana, "main", [], ReapplyMode.NewDocuments, Ct);
        (await plane.AttributeCitationsAsync(Ana, "main", null!, Ct)).Warnings.Should().BeEmpty();
        await plane.EnsureTenantAsync(Ana, "main", null!, Ct);
        (await plane.EraseTenantAsync(Ana, "main", Ct)).Component.Should().Be("prism-rag");
        (await plane.ForgetUserAsync(Ana, "main", "ana", Ct)).Component.Should().Be("prism-rag");
        (await plane.ForwardAsync(Ana, "main", null!, Ct)).Status.Should().Be(404);
        plane.Calls.Should().HaveCount(10).And.OnlyContain(c => c.Binding == "main");

        await FluentActions.Awaiting(async () => await plane.GetCatalogueAsync(Ana, "other", Ct)).Should().ThrowAsync<PlaneException>()
            .Where(e => e.Error.Code == StudioErrors.NotFound);
    }
}

/// <summary>T10.5: the context plane's fake retrieves the passages of the datasets named that share a word with the question, within the grants a test
/// sets, and keeps memories' searches and writes.</summary>
public sealed class FakeKnowledgeTests
{
    private static readonly Principal Ana = new(new WorkspaceId("acme"), "user:ana", PrincipalKind.User);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Retrieval_answers_matching_passages_within_the_grants_and_memories_are_kept()
    {
        var plane = new FakeContextPlane { EnforcePermissions = false }.Bind(Ana.Workspace, "main");
        plane.Passages["ds_a"] = [new ContextPassage("c1", "Annual leave is generous.", "ds_a", "d1"), new ContextPassage("c2", "Nothing related.", "ds_a", "d1")];
        plane.Passages["ds_b"] = [new ContextPassage("c3", "Annual budgets close in March.", "ds_b", "d2")];

        var all = await plane.RetrieveAsync(Ana, "main", new ContextRetrievalRequest("annual review", ["ds_a", "ds_b"]) { TopN = 5 }, Ct);
        all.Passages.Select(p => p.Chunk).Should().Equal("c1", "c3");
        all.Strategy.Should().Be("hybrid");
        plane.Grants["user:ana"] = ["ds_b"];
        (await plane.RetrieveAsync(Ana, "main", new ContextRetrievalRequest("annual review", ["ds_a", "ds_b"]), Ct)).Passages.Select(p => p.Chunk).Should().Equal("c3");
        plane.Retrievals.Should().HaveCount(2);

        plane.Memories["mem"] = [new ContextMemoryItem("m1", "semantic", "Likes tea."), new ContextMemoryItem("m2", "semantic", "Works Fridays.")];
        (await plane.SearchMemoryAsync(Ana, "main", "mem", new ContextMemoryQuery("tea") { TopN = 1 }, Ct)).Should().ContainSingle().Which.Id.Should().Be("m1");
        (await plane.SearchMemoryAsync(Ana, "main", "other", new ContextMemoryQuery("tea"), Ct)).Should().BeEmpty();
        await plane.WriteMemoryAsync(Ana, "main", "mem", [new ContextMemoryMessage("user", "I like tea.")], Ct);
        plane.MemoryWrites.Should().ContainSingle().Which.Memory.Should().Be("mem");

        plane.Attribution = r => new CitationResult(Plans.PlanJson.EmptyObject, Plans.PlanJson.EmptyObject) { Text = r.Text };
        (await plane.AttributeCitationsAsync(Ana, "main", new CitationRequest("Hi [ID:1].", []), Ct)).Text.Should().Be("Hi [ID:1].");
        plane.Attributions.Should().ContainSingle();
    }

    [Fact]
    public async Task A_plane_written_before_knowledge_at_run_time_answers_unsupported()
    {
        IContextPlane plane = new OldPlane();
        foreach (var call in new Func<Task>[]
                 {
                     async () => await plane.RetrieveAsync(Ana, "main", new ContextRetrievalRequest("q", ["d"]), Ct),
                     async () => await plane.SearchMemoryAsync(Ana, "main", "m", new ContextMemoryQuery("q"), Ct),
                     async () => await plane.WriteMemoryAsync(Ana, "main", "m", [], Ct),
                 })
        {
            await call.Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.PlaneUnsupported);
        }

        foreach (var call in new Func<Task>[]
                 {
                     async () => await NullContextPlane.Instance.RetrieveAsync(Ana, "main", new ContextRetrievalRequest("q", ["d"]), Ct),
                     async () => await NullContextPlane.Instance.SearchMemoryAsync(Ana, "main", "m", new ContextMemoryQuery("q"), Ct),
                     async () => await NullContextPlane.Instance.WriteMemoryAsync(Ana, "main", "m", [], Ct),
                 })
        {
            await call.Should().ThrowAsync<PlaneException>().Where(e => e.Error.Code == StudioErrors.ContextNotInstalled);
        }
    }

    /// <summary>A plane of an extension written before T10.5: every member it has is the null plane's.</summary>
    private sealed class OldPlane : IContextPlane
    {
        private static readonly IContextPlane Null = NullContextPlane.Instance;

        public string Component => Null.Component;

        public bool IsAvailable => Null.IsAvailable;

        public ValueTask<PlaneHealth> CheckAsync(CancellationToken ct) => Null.CheckAsync(ct);

        public IReadOnlyList<string> Bindings(WorkspaceId workspace) => Null.Bindings(workspace);

        public ValueTask<PlaneHealth> CheckBindingAsync(Principal by, string binding, CancellationToken ct) => Null.CheckBindingAsync(by, binding, ct);

        public ValueTask<ContextCatalogue> GetCatalogueAsync(Principal by, string binding, CancellationToken ct) => Null.GetCatalogueAsync(by, binding, ct);

        public ValueTask<IReadOnlyList<Canvas.Validation.Finding>> ValidateTemplatesAsync(Principal by, string binding, IReadOnlyList<Plans.TemplateDocument> templates, CancellationToken ct) =>
            Null.ValidateTemplatesAsync(by, binding, templates, ct);

        public ValueTask<TemplateTestResult> TestTemplateAsync(Principal by, string binding, TemplateTestRequest request, CancellationToken ct) => Null.TestTemplateAsync(by, binding, request, ct);

        public ValueTask<ContextPublication> PublishAsync(Principal by, string binding, Plans.ContextPlan plan, CancellationToken ct) => Null.PublishAsync(by, binding, plan, ct);

        public ValueTask<IReadOnlyList<DatasetActivation>> PreviewActivationAsync(Principal by, string binding, IReadOnlyList<Plans.DatasetPin> pins, CancellationToken ct) =>
            Null.PreviewActivationAsync(by, binding, pins, ct);

        public ValueTask<IReadOnlyList<DatasetActivation>> ActivateAsync(Principal by, string binding, IReadOnlyList<Plans.DatasetPin> pins, ReapplyMode reapply, CancellationToken ct) =>
            Null.ActivateAsync(by, binding, pins, reapply, ct);

        public ValueTask<CitationResult> AttributeCitationsAsync(Principal by, string binding, CitationRequest request, CancellationToken ct) => Null.AttributeCitationsAsync(by, binding, request, ct);

        public ValueTask EnsureTenantAsync(Principal by, string binding, ContextLimits limits, CancellationToken ct) => Null.EnsureTenantAsync(by, binding, limits, ct);

        public ValueTask<ErasureReport> EraseTenantAsync(Principal by, string binding, CancellationToken ct) => Null.EraseTenantAsync(by, binding, ct);

        public ValueTask<ErasureReport> ForgetUserAsync(Principal by, string binding, string subject, CancellationToken ct) => Null.ForgetUserAsync(by, binding, subject, ct);

        public ValueTask<ForwardedResponse> ForwardAsync(Principal by, string binding, ForwardedRequest request, CancellationToken ct) => Null.ForwardAsync(by, binding, request, ct);
    }
}
